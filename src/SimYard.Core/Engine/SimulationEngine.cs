using System.Diagnostics.CodeAnalysis;
using SimYard.Core.Components;

namespace SimYard.Core.Engine;

/// <summary>
/// 仿真内核。固定步长、双缓冲、确定性推进。
/// </summary>
/// <remarks>
/// <para>线程模型：只有一个调度线程调用 <see cref="Advance"/>；协议线程通过 <see cref="EnqueueWrite"/>
/// 提交写入（点位值立即生效），通过 <see cref="Snapshot(string)"/> 读取当前值。</para>
/// <para>推进顺序：各组件计算输出 → 提交信号并重建输入 → 各组件推进内部状态 → 仿真时间前进一个步长。</para>
/// <para>组件之间不需要拓扑排序：反馈信号滞后一个步长，闭环因此天然可用。</para>
/// </remarks>
public sealed class SimulationEngine
{
    private readonly object _gate = new();

    private readonly List<IComponent> _components = [];
    private readonly Dictionary<string, IComponent> _componentsById = new(StringComparer.Ordinal);
    private readonly List<Connection> _connections = [];
    private readonly HashSet<(string ComponentId, string Port)> _connectedInputs = [];

    private readonly Dictionary<string, Tag> _tagDefinitions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TagQuality> _tagQualities = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _tagTimestamps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, double>> _tagValuesByComponent = new(StringComparer.Ordinal);

    private readonly Dictionary<string, Dictionary<string, double>> _parameters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, double>> _inputs = new(StringComparer.Ordinal);
    private readonly Dictionary<(string ComponentId, string Port), double> _published = [];
    private readonly Dictionary<(string ComponentId, string Port), double> _pending = [];

    private readonly List<TagState> _changedTags = [];
    private readonly List<(string EventId, string ComponentId, string TagName)> _events = [];

    /// <summary>仿真步提交后在锁外发出。不含未来计划，事件订阅方不得阻塞步进。</summary>
    public event Action<SimulationEvent>? EventOccurred;

    /// <summary>点位值或质量变化时触发。订阅方不得在回调内同步调用引擎的写方法。</summary>
    public event Action<TagState>? TagChanged;

    /// <summary>组件写日志时触发。</summary>
    public event Action<string, string, string>? Logged;

    /// <summary>仿真步长（秒）。</summary>
    public double StepSeconds { get; }

    /// <summary>当前仿真时刻。</summary>
    public DateTimeOffset SimTime { get; private set; }

    /// <summary>已推进的步数。</summary>
    public long StepCount { get; private set; }

    /// <summary>场景内的组件。</summary>
    public IReadOnlyList<IComponent> Components => _components;

    /// <summary>全部点位定义，按「组件Id.点位名」索引。</summary>
    public IReadOnlyDictionary<string, Tag> TagDefinitions
    {
        get
        {
            lock (_gate)
            {
                return new Dictionary<string, Tag>(_tagDefinitions, StringComparer.Ordinal);
            }
        }
    }

    /// <summary>创建引擎。</summary>
    /// <param name="stepSeconds">仿真步长（秒）。</param>
    /// <param name="startTime">仿真起始时刻。</param>
    public SimulationEngine(double stepSeconds = 0.1, DateTimeOffset? startTime = null)
    {
        if (!double.IsFinite(stepSeconds) || stepSeconds < 1.0 / TimeSpan.TicksPerSecond
            || stepSeconds >= TimeSpan.MaxValue.TotalSeconds)
        {
            throw new ArgumentOutOfRangeException(nameof(stepSeconds), "步长必须为可表示的正时间间隔。");
        }

        StepSeconds = stepSeconds;
        SimTime = startTime ?? DateTimeOffset.UnixEpoch;
    }

    /// <summary>加入一个组件并初始化。</summary>
    public void Add(IComponent component, IReadOnlyDictionary<string, double>? parameters = null)
    {
        ArgumentNullException.ThrowIfNull(component);

        lock (_gate)
        {
            if (!_componentsById.TryAdd(component.Id, component))
            {
                throw new InvalidOperationException($"组件 Id 重复：{component.Id}");
            }

            _components.Add(component);
            _inputs[component.Id] = new Dictionary<string, double>(StringComparer.Ordinal);
            _tagValuesByComponent[component.Id] = new Dictionary<string, double>(StringComparer.Ordinal);
            _parameters[component.Id] = parameters is null
                ? new Dictionary<string, double>(StringComparer.Ordinal)
                : new Dictionary<string, double>(parameters, StringComparer.Ordinal);

            component.Initialize(new ComponentContext(this, component));
        }
    }

    /// <summary>加入一条连线。</summary>
    public void Connect(Connection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        lock (_gate)
        {
            Port source = RequirePort(connection.SourceComponentId, connection.SourcePort, PortDirection.Out);
            Port target = RequirePort(connection.TargetComponentId, connection.TargetPort, PortDirection.In);
            if (source.Kind != target.Kind)
            {
                throw new InvalidOperationException($"端口类型不匹配：{source.Name} → {target.Name}。");
            }

            if (!_connectedInputs.Add((connection.TargetComponentId, connection.TargetPort)))
            {
                throw new InvalidOperationException($"输入端口已连接：{connection.TargetComponentId}.{target.Name}。");
            }

            _connections.Add(connection);
        }
    }

    private Port RequirePort(string id, string name, PortDirection direction)
    {
        if (_componentsById.TryGetValue(id, out IComponent? component)
            && component.Ports.FirstOrDefault(p => p.Name == name && p.Direction == direction) is Port port)
        {
            return port;
        }

        throw new InvalidOperationException($"组件或端口不存在，或方向不正确：{id}.{name} ({direction})。");
    }

    /// <summary>推进指定步数。</summary>
    public void Advance(int steps = 1)
    {
        for (var i = 0; i < steps; i++)
        {
            AdvanceOnce();
        }
    }

    /// <summary>
    /// 提交一条外部写入。
    /// </summary>
    /// <remarks>
    /// 点位值立即更新，外部紧接着读回就是新值——这符合 Modbus 语义（写成功响应即表示已写入）。
    /// 设备从下一步开始处理给定值。实际输出的变化还取决于设备惯性和连线延迟。
    /// </remarks>
    public void EnqueueWrite(TagWriteCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);

        TryWriteBatch([command]);
    }

    /// <summary>整批验证、一次提交。空批次、重复点位或任一写入不合法时整批不生效。</summary>
    public bool TryWriteBatch(IReadOnlyList<TagWriteCommand> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        return CommitWrites(commands, null);
    }

    /// <summary>
    /// 在同一临界区内由一致快照计算整批写入。适用于部分寄存器的读改写。
    /// prepare 只能做同步纯计算，不可执行 I/O 或回调引擎；计算抛错时不提交。
    /// </summary>
    public bool TryWriteBatch(Func<IReadOnlyList<TagState>, IReadOnlyList<TagWriteCommand>> prepare)
    {
        ArgumentNullException.ThrowIfNull(prepare);
        return CommitWrites(null, prepare);
    }

    private bool CommitWrites(
        IReadOnlyList<TagWriteCommand>? commands,
        Func<IReadOnlyList<TagState>, IReadOnlyList<TagWriteCommand>>? prepare)
    {
        List<TagState> changes = [];
        lock (_gate)
        {
            // 复制一次，确保验证和提交看到相同的顺序与内容。
            TagWriteCommand[] batch = (prepare is null ? commands! : prepare(Snapshot())).ToArray();
            if (batch.Length == 0)
            {
                return false;
            }

            HashSet<(string, string)> targets = [];
            foreach (TagWriteCommand command in batch)
            {
                if (!targets.Add((command.ComponentId, command.TagName)) || !CanWrite(command))
                {
                    return false;
                }
            }

            foreach (TagWriteCommand command in batch)
            {
                if (SetTagValue(command.ComponentId, command.TagName, command.Value) is TagState changed)
                {
                    changes.Add(changed);
                }
            }
        }

        // 订阅方在首次通知时就能读到整批结果；不要再加入下一步的设备变更队列。
        foreach (TagState state in changes)
        {
            TagChanged?.Invoke(state);
        }

        return true;
    }

    private bool CanWrite(TagWriteCommand command)
    {
        if (!_tagValuesByComponent.TryGetValue(command.ComponentId, out var values)
            || !values.ContainsKey(command.TagName)
            || !_tagDefinitions.TryGetValue(Key(command.ComponentId, command.TagName), out Tag? tag))
        {
            Logged?.Invoke(command.ComponentId, "Warn", $"写入未声明的点位：{command.TagName}");
            return false;
        }

        if (tag.Access == TagAccess.Read)
        {
            Logged?.Invoke(command.ComponentId, "Warn", $"点位 {command.TagName} 是只读的测量值，忽略外部写入。");
            return false;
        }

        if (!double.IsFinite(command.Value) || command.Value < tag.Min || command.Value > tag.Max
            || (tag.DataType == DataType.Bool && command.Value is not (0 or 1)))
        {
            Logged?.Invoke(command.ComponentId, "Warn", $"点位 {command.TagName} 的给定值不在有效范围内。");
            return false;
        }

        return true;
    }

    /// <summary>读取当前全部点位的状态快照。</summary>
    public IReadOnlyList<TagState> Snapshot()
    {
        lock (_gate)
        {
            var result = new List<TagState>();
            foreach (var (componentId, values) in _tagValuesByComponent)
            {
                foreach (var (tagName, value) in values)
                {
                    var key = Key(componentId, tagName);
                    result.Add(new TagState(
                        componentId,
                        tagName,
                        value,
                        _tagQualities[key],
                        _tagTimestamps[key]));
                }
            }

            return result;
        }
    }

    /// <summary>在一次锁内按请求顺序读取指定点，保留重复项；找不到点位时抛出 KeyNotFoundException。</summary>
    /// <remarks>
    /// 供一次协议请求只复制所需数值。读到同一时刻的状态，不代表各点同时采样；停测点可能仍是旧值。
    /// 需要判定有效性时，同批读取映射的质量点，或使用带质量和采样时刻的 <see cref="Snapshot()"/>。
    /// </remarks>
    public double[] SnapshotValues(IReadOnlyList<(string ComponentId, string TagName)> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        double[] values = new double[points.Count];
        lock (_gate)
        {
            for (int i = 0; i < values.Length; i++)
            {
                (string id, string tag) = points[i];
                values[i] = _tagValuesByComponent[id][tag];
            }
        }

        return values;
    }

    /// <summary>读取单个点位的当前值。</summary>
    public bool TryGetTagValue(string componentId, string tagName, out double value)
    {
        lock (_gate)
        {
            if (_tagValuesByComponent.TryGetValue(componentId, out var values))
            {
                return values.TryGetValue(tagName, out value);
            }

            value = 0;
            return false;
        }
    }

    /// <summary>读取某个组件的全部点位状态快照。</summary>
    public IReadOnlyList<TagState> Snapshot(string componentId)
    {
        lock (_gate)
        {
            if (!_tagValuesByComponent.TryGetValue(componentId, out var values))
            {
                return [];
            }

            var result = new List<TagState>(values.Count);
            foreach (var (tagName, value) in values)
            {
                var key = Key(componentId, tagName);
                result.Add(new TagState(componentId, tagName, value, _tagQualities[key], _tagTimestamps[key]));
            }

            return result;
        }
    }

    /// <summary>读取单个点位的定义。</summary>
    public bool TryGetTag(string componentId, string tagName, [NotNullWhen(true)] out Tag? tag)
    {
        lock (_gate)
        {
            return _tagDefinitions.TryGetValue(Key(componentId, tagName), out tag);
        }
    }

    private void AdvanceOnce()
    {
        List<TagState> changed;
        SimulationEvent[] events = [];

        lock (_gate)
        {
            changed = [];

            foreach (var component in _components)
            {
                component.ComputeOutputs(StepSeconds);
            }

            // 提交信号：未重写的端口保持上一轮的值（保持语义）。
            foreach (var (key, value) in _pending)
            {
                _published[key] = value;
            }

            _pending.Clear();
            RebuildInputs();

            foreach (var component in _components)
            {
                component.ApplyState(StepSeconds);
            }

            SimTime += TimeSpan.FromSeconds(StepSeconds);
            StepCount++;

            changed.AddRange(_changedTags);
            _changedTags.Clear();
            if (_events.Count > 0)
            {
                // 此处才确定事件所属的提交步；点位时间戳可能来自步内写入或更早的有效采样。
                events = _events.Select(e => new SimulationEvent(
                    e.EventId, e.ComponentId, e.TagName, StepCount, SimTime)).ToArray();
                _events.Clear();
            }
        }

        foreach (var state in changed)
        {
            TagChanged?.Invoke(state);
        }

        foreach (SimulationEvent transition in events)
        {
            EventOccurred?.Invoke(transition);
        }
    }

    private void RebuildInputs()
    {
        foreach (var inputs in _inputs.Values)
        {
            inputs.Clear();
        }

        foreach (var connection in _connections)
        {
            if (_published.TryGetValue((connection.SourceComponentId, connection.SourcePort), out double value))
            {
                _inputs[connection.TargetComponentId][connection.TargetPort] = value;
            }
        }
    }

    internal IReadOnlyDictionary<string, double> GetInputs(string componentId) =>
        _inputs.TryGetValue(componentId, out var inputs) ? inputs : EmptyNumbers;

    internal IReadOnlyDictionary<string, double> GetParameters(string componentId) =>
        _parameters.TryGetValue(componentId, out var parameters) ? parameters : EmptyNumbers;

    internal IReadOnlyDictionary<string, Tag> GetTagDefinitions(string componentId)
    {
        var prefix = componentId + ".";
        var result = new Dictionary<string, Tag>(StringComparer.Ordinal);
        foreach (var (key, tag) in _tagDefinitions)
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal))
            {
                result[tag.Name] = tag;
            }
        }

        return result;
    }

    internal IReadOnlyDictionary<string, double> GetTagValues(string componentId) =>
        _tagValuesByComponent.TryGetValue(componentId, out var values) ? values : EmptyNumbers;

    internal void DeclareTag(string componentId, Tag tag, double initialValue = 0)
    {
        _tagDefinitions[Key(componentId, tag.Name)] = tag;
        SetTagValue(componentId, tag.Name, initialValue, tag.InitialQuality);
    }

    internal void WriteOutput(string componentId, string portName, double value) =>
        _pending[(componentId, portName)] = value;

    internal void RecordEvent(string componentId, string tagName, string eventId)
    {
        if (!_tagValuesByComponent[componentId].ContainsKey(tagName))
        {
            throw new InvalidOperationException($"事件引用了未声明点位：{componentId}.{tagName}");
        }

        _events.Add((eventId, componentId, tagName));
    }

    internal void MarkUnavailable(string componentId, string tagName)
    {
        string key = Key(componentId, tagName);
        if (_tagDefinitions[key].Access == TagAccess.Write || _tagQualities[key] == TagQuality.Bad)
        {
            return;
        }

        _tagQualities[key] = TagQuality.Bad;
        _changedTags.Add(new TagState(componentId, tagName, _tagValuesByComponent[componentId][tagName],
            TagQuality.Bad, _tagTimestamps[key]));
    }

    internal void WriteTag(string componentId, string tagName, double value)
    {
        var key = Key(componentId, tagName);
        if (!_tagDefinitions.TryGetValue(key, out var tag))
        {
            Logged?.Invoke(componentId, "Warn", $"写入未声明的点位：{tagName}");
            return;
        }

        if (tag.Access == TagAccess.Write)
        {
            Logged?.Invoke(componentId, "Warn", $"点位 {tagName} 是外部给定值，组件不应写入，已忽略。");
            return;
        }

        // 过程失效时保留最后有效值，避免将非有限数值标为 Good 并送给协议编码器。
        TagQuality quality = TagQuality.Good;
        if (!double.IsFinite(value))
        {
            value = _tagValuesByComponent[componentId][tagName];
            quality = TagQuality.Bad;
        }

        if (SetTagValue(componentId, tagName, value, quality) is TagState changed)
        {
            _changedTags.Add(changed);
        }
    }

    /// <summary>每次有效刷新更新时间戳；仅在值或质量改变时产生变更事件。</summary>
    private TagState? SetTagValue(string componentId, string tagName, double value, TagQuality quality = TagQuality.Good)
    {
        Dictionary<string, double> values = _tagValuesByComponent[componentId];
        string key = Key(componentId, tagName);
        bool changed = !values.TryGetValue(tagName, out double old) || old != value || _tagQualities[key] != quality;

        values[tagName] = value;
        _tagQualities[key] = quality;
        _tagTimestamps[key] = SimTime;

        return changed ? new TagState(componentId, tagName, value, quality, SimTime) : null;
    }

    /// <summary>记录一条日志。</summary>
    public void Log(string componentId, string level, string message) =>
        Logged?.Invoke(componentId, level, message);

    private static string Key(string componentId, string tagName) => $"{componentId}.{tagName}";

    private static readonly Dictionary<string, double> EmptyNumbers = new(StringComparer.Ordinal);
}
