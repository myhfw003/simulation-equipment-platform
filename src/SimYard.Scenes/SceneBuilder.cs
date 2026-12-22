using System.Globalization;
using SimYard.Core;
using SimYard.Core.Components;
using SimYard.Core.Engine;
using SimYard.Protocols.Abstractions;

namespace SimYard.Scenes;

/// <summary>构建好的场景。</summary>
/// <param name="Engine">仿真内核。</param>
/// <param name="RegisterBindings">Modbus 寄存器绑定。</param>
/// <param name="StartTime">仿真起始时刻。</param>
/// <param name="ComponentTypes">组件 Id 到类型名的对照，供界面显示组件清单。</param>
public sealed record BuiltScene(
    SimulationEngine Engine,
    IReadOnlyList<RegisterBinding> RegisterBindings,
    DateTimeOffset StartTime,
    IReadOnlyDictionary<string, string> ComponentTypes);

/// <summary>
/// 场景构建器：把场景模板变成可运行的引擎实例。
/// </summary>
/// <remarks>
/// 组件类型通过 <see cref="Register(string, Func{SceneTemplate, ComponentTemplate, IComponent}, DeviceTypeSpec)"/> 注册，构建器只认识类型名，不认识具体实现。
/// 这样新增设备类型不需要改构建器。
/// </remarks>
public sealed class SceneBuilder
{
    private readonly Dictionary<string, Func<SceneTemplate, ComponentTemplate, IComponent>> _factories =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, DeviceTypeSpec> _specs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>注册一个组件类型。</summary>
    public SceneBuilder Register(string type, Func<SceneTemplate, ComponentTemplate, IComponent> factory)
    {
        _factories[type] = factory;
        return this;
    }

    /// <summary>
    /// 注册一个组件类型，并给出它的显示名、分类与可调参数。
    /// </summary>
    /// <remarks>
    /// 参数是设备作者的约定，平台不猜；端口与点位则由实际构建的组件推导。
    /// </remarks>
    public SceneBuilder Register(
        string type,
        Func<SceneTemplate, ComponentTemplate, IComponent> factory,
        DeviceTypeSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        _factories[type] = factory;
        _specs[type] = spec;
        return this;
    }

    /// <summary>已注册的组件类型。</summary>
    public IReadOnlyCollection<string> RegisteredTypes => _factories.Keys;

    /// <summary>
    /// 列出各设备类型的元数据：端口、点位与可调参数。
    /// </summary>
    /// <remarks>
    /// 端口与点位取自实际构建出来的组件，不是另写一份描述。
    /// 这样设备改了端口或点位，界面上的元数据自动跟着变，不会出现两处不一致。
    /// </remarks>
    public IReadOnlyList<DeviceTypeDescriptor> DescribeTypes()
    {
        List<DeviceTypeDescriptor> result = [];
        foreach (string type in _factories.Keys.OrderBy(name => name, StringComparer.Ordinal))
        {
            _specs.TryGetValue(type, out DeviceTypeSpec? spec);
            result.Add(new DeviceTypeDescriptor(
                type,
                spec?.DisplayName ?? type,
                spec?.Category ?? "其他",
                ProbePorts(type),
                ProbeTags(type),
                spec?.Parameters ?? [],
                spec?.Manufacturer ?? string.Empty,
                spec?.Model ?? string.Empty)
            {
                Calibrations = spec?.Calibrations ?? [],
                Wires = spec?.Wires ?? [],
                ShortName = spec?.ShortName ?? string.Empty,
            });
        }

        return result;
    }

    // 探针场景：只放一个组件，不连线。用于读出该类型的端口与已声明点位。
    private IComponent Probe(string type)
    {
        SceneTemplate template = new()
        {
            Name = $"probe-{type}",
            Components = [new ComponentTemplate { Id = "probe", Type = type }],
        };
        BuiltScene scene = Build(template);
        return scene.Engine.Components[0];
    }

    private IReadOnlyList<DevicePortDescriptor> ProbePorts(string type)
    {
        try
        {
            return
            [
                .. Probe(type).Ports
                    .Select(port => new DevicePortDescriptor(
                        port.Name, port.Direction.ToString(), port.Kind.ToString())),
            ];
        }
        catch (Exception)
        {
            // 某些类型在缺少场景上下文时构造不出来。宁可少一项，也不能让整个清单失败。
            return [];
        }
    }

    /// <summary>
    /// 给定参数下这个类型实际会声明的点位。
    /// </summary>
    /// <remarks>
    /// 有些类型按参数增减点位：温度探头打开 <c>exposeQualityPoint</c> 才会声明质量点。
    /// 地址分配与接线单必须用这里的清单，不能拿类型在默认参数下的
    /// <see cref="DeviceTypeDescriptor.Tags"/>，否则参数打开了质量点、寄存器却没分到。
    /// </remarks>
    public IReadOnlyList<DeviceTagDescriptor> DescribeTags(string type, IReadOnlyDictionary<string, double>? parameters)
    {
        if (parameters is null || parameters.Count == 0)
        {
            return ProbeTags(type);
        }

        try
        {
            SceneTemplate template = new()
            {
                Name = $"probe-{type}",
                Components =
                [
                    new ComponentTemplate
                    {
                        Id = "probe",
                        Type = type,
                        Parameters = parameters.ToDictionary(pair => pair.Key, pair => pair.Value),
                    },
                ],
            };
            return TagsOf(Build(template));
        }
        catch (Exception)
        {
            // 参数组合本身不合法时退回默认点位清单；真正的场景构建仍会按参数报错。
            return ProbeTags(type);
        }
    }

    private IReadOnlyList<DeviceTagDescriptor> ProbeTags(string type)
    {
        try
        {
            SceneTemplate template = new()
            {
                Name = $"probe-{type}",
                Components = [new ComponentTemplate { Id = "probe", Type = type }],
            };
            return TagsOf(Build(template));
        }
        catch (Exception)
        {
            return [];
        }
    }

    private static IReadOnlyList<DeviceTagDescriptor> TagsOf(BuiltScene scene) =>
    [
        // 按声明顺序排：点表的地址顺序跟仪表的量程顺序一致，
        // 温度在湿度前面，而不是按名字的字母顺序。
        .. scene.Engine.GetTagsInDeclarationOrder("probe")
            .Select(tag => new DeviceTagDescriptor(
                tag.Name,
                tag.DisplayName,
                tag.EffectiveSemantic.ToString(),
                tag.Access.ToString(),
                tag.DataType.ToString(),
                tag.Unit,
                tag.Min,
                tag.Max,
                tag.Scale,
                tag.Offset)),
    ];

    /// <summary>按模板构建场景。</summary>
    public BuiltScene Build(SceneTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);

        ValidateTemplate(template);
        DateTimeOffset startTime = ParseStartTime(template.StartTime);
        SimulationEngine engine = new(template.StepSeconds, startTime);

        foreach (ComponentTemplate item in template.Components)
        {
            if (!_factories.TryGetValue(item.Type, out var factory))
            {
                throw new SceneValidationException($"组件 {item.Id} 的类型未注册：{item.Type}。");
            }

            IComponent component = factory(template, item);
            engine.Add(component, item.Parameters);
        }

        foreach (ConnectionTemplate connection in template.Connections)
        {
            (string sourceId, string sourcePort) = SplitEndpoint(connection.From);
            (string targetId, string targetPort) = SplitEndpoint(connection.To);
            try
            {
                engine.Connect(new Connection(sourceId, sourcePort, targetId, targetPort));
            }
            catch (InvalidOperationException exception)
            {
                throw new SceneValidationException($"连线 {connection.From} → {connection.To}：{exception.Message}");
            }
        }

        Dictionary<string, string> componentTypes = template.Components.ToDictionary(
            item => item.Id, item => item.Type, StringComparer.Ordinal);
        BuiltScene scene = new(engine, BuildBindings(template, engine), startTime, componentTypes);
        ApplyFaults(template, scene);
        return scene;
    }

    /// <summary>
    /// 把模板里声明的故障交给内核。
    /// </summary>
    /// <remarks>
    /// 故障在内核统一施加：新增设备类型不必实现自己的停测、漂移与噪声逻辑，
    /// 同一故障在不同设备上的表现也一致。
    /// </remarks>
    private static void ApplyFaults(SceneTemplate template, BuiltScene scene)
    {
        foreach (FaultTemplate item in template.Faults)
        {
            if (!Enum.TryParse(item.Kind, ignoreCase: true, out FaultKind kind))
            {
                throw new SceneValidationException($"未知的故障种类：{item.Kind}。");
            }

            double end = item.EndSeconds ?? double.MaxValue;
            if (!double.IsFinite(item.StartSeconds) || item.StartSeconds < 0
                || !double.IsFinite(end) || end < item.StartSeconds)
            {
                throw new SceneValidationException($"故障 {item.Component}.{item.Tag} 的时间窗无效。");
            }

            if (!double.IsFinite(item.Magnitude))
            {
                throw new SceneValidationException($"故障 {item.Component}.{item.Tag} 的幅度无效。");
            }

            FaultRule rule = new(item.Component, item.Tag, kind, item.StartSeconds, end, item.Magnitude, item.Seed);
            try
            {
                scene.Engine.AddFault(rule);
            }
            catch (InvalidOperationException exception)
            {
                throw new SceneValidationException($"故障声明无效：{exception.Message}");
            }
        }
    }

    private static void ValidateTemplate(SceneTemplate template)
    {
        if (template.SchemaVersion != 1)
        {
            throw new SceneValidationException("仅支持 schemaVersion = 1 的模板。");
        }

        if (!double.IsFinite(template.StepSeconds) || template.StepSeconds < 0.1 || template.StepSeconds > 86400)
        {
            throw new SceneValidationException("stepSeconds 必须在 0.1 至 86400 秒之间。");
        }

        if (template.Components is not { Count: > 0 } || template.Connections is null || template.Bindings is null
            || template.Faults is null)
        {
            throw new SceneValidationException("模板必须包含组件，且 connections、bindings、faults 不能为 null。");
        }

        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (ComponentTemplate item in template.Components)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Id)
                || item.Id.Any(c => c is '.' or '/' or '+' or '#' || char.IsControl(c))
                || !ids.Add(item.Id))
            {
                throw new SceneValidationException($"组件 id 为空、重复或含保留字符：{item?.Id}。");
            }

            if (string.IsNullOrWhiteSpace(item.Type) || item.Parameters is null
                || item.Parameters.Any(pair => !double.IsFinite(pair.Value)))
            {
                throw new SceneValidationException($"组件 {item.Id} 的 type 或 parameters 无效。");
            }
        }

        if (template.Connections.Any(c => c is null || string.IsNullOrWhiteSpace(c.From)
            || string.IsNullOrWhiteSpace(c.To)))
        {
            throw new SceneValidationException("每条连线都必须指定 from 和 to 端点。");
        }
    }

    private static List<RegisterBinding> BuildBindings(SceneTemplate template, SimulationEngine engine)
    {
        List<RegisterBinding> bindings = [];
        HashSet<(RegisterArea, int)> used = [];
        foreach (BindingTemplate item in template.Bindings)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Component) || string.IsNullOrWhiteSpace(item.Tag)
                || string.IsNullOrWhiteSpace(item.Area) || string.IsNullOrWhiteSpace(item.Order)
                || !engine.TryGetTag(item.Component, item.Tag, out Tag? tag))
            {
                throw new SceneValidationException($"绑定的点位或区域设置无效：{item?.Component}.{item?.Tag}。");
            }

            RegisterArea area = ParseArea(item.Area);
            if ((area is RegisterArea.Coil or RegisterArea.DiscreteInput) && tag.DataType != DataType.Bool)
            {
                throw new SceneValidationException($"绑定 {item.Component}.{item.Tag} 不是布尔点位，不能用于位区域。");
            }

            int width = RegisterBinding.WordCount(tag.DataType);
            if (item.Base is not (0 or 1) || item.Address < 0 || item.Address > ushort.MaxValue - width + 1)
            {
                throw new SceneValidationException($"绑定 {item.Component}.{item.Tag} 的 address 或 base 超出范围。");
            }

            for (int offset = 0; offset < width; offset++)
            {
                if (!used.Add((area, item.Address + offset)))
                {
                    throw new SceneValidationException($"寄存器地址重复：{item.Area}:{item.Address + offset}。");
                }
            }

            bindings.Add(new RegisterBinding
            {
                ComponentId = item.Component,
                TagName = item.Tag,
                Area = area,
                StartAddress = checked((ushort)item.Address),
                ByteOrder = ParseByteOrder(item.Order),
                AddressBase = item.Base,
            });
        }

        return bindings;
    }

    /// <summary>按固定日期与 UTC 解释模板内的 HH:mm:ss，不接受天数或负时间。</summary>
    public static DateTimeOffset ParseStartTime(string value)
    {
        if (!TimeOnly.TryParseExact(value, "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly time))
        {
            throw new SceneValidationException("startTime 必须是有效的 HH:mm:ss 时刻。");
        }

        return new DateTimeOffset(2026, 1, 1, time.Hour, time.Minute, time.Second, TimeSpan.Zero);
    }

    private static (string ComponentId, string Port) SplitEndpoint(string endpoint)
    {
        int separator = endpoint.IndexOf('.', StringComparison.Ordinal);
        if (separator <= 0 || separator == endpoint.Length - 1)
        {
            throw new SceneValidationException($"连线的端点格式应为「组件Id.端口名」：{endpoint}");
        }

        return (endpoint[..separator], endpoint[(separator + 1)..]);
    }

    private static RegisterArea ParseArea(string value) => value.ToLowerInvariant() switch
    {
        "coil" => RegisterArea.Coil,
        "discrete" => RegisterArea.DiscreteInput,
        "input" => RegisterArea.InputRegister,
        "holding" => RegisterArea.HoldingRegister,
        _ => throw new SceneValidationException($"未知的寄存器区：{value}"),
    };

    private static ByteOrder ParseByteOrder(string value) => value.ToUpperInvariant() switch
    {
        "ABCD" => ByteOrder.ABCD,
        "BADC" => ByteOrder.BADC,
        "CDAB" => ByteOrder.CDAB,
        "DCBA" => ByteOrder.DCBA,
        _ => throw new SceneValidationException($"未知的字节序：{value}"),
    };
}
