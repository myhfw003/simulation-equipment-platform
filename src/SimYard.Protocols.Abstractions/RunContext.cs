using SimYard.Core;
using SimYard.Core.Engine;

namespace SimYard.Protocols.Abstractions;

/// <summary>
/// 运行实例在协议层看到的句柄。适配器通过它访问引擎、点位、绑定配置与写入入口。
/// </summary>
public sealed class RunContext
{
    /// <summary>运行实例 Id。</summary>
    public required string RunId { get; init; }

    /// <summary>仿真内核。</summary>
    public required SimulationEngine Engine { get; init; }

    /// <summary>该实例的全部点位定义，按「组件Id.点位名」索引。</summary>
    public IReadOnlyDictionary<string, Tag> Tags => Engine.TagDefinitions;

    /// <summary>Modbus 寄存器绑定。</summary>
    public IReadOnlyList<RegisterBinding> RegisterBindings { get; init; } = [];

    /// <summary>
    /// Modbus 接入分区。为空时从站按单一站号处理 <see cref="RegisterBindings"/> 里的全部绑定，
    /// 与既有场景的行为一致。
    /// </summary>
    /// <remarks>
    /// 有分区时，站点按请求里的站号路由到对应分区；分区里的地址空间互相独立。
    /// </remarks>
    public IReadOnlyList<ModbusPartition> ModbusPartitions { get; init; } = [];

    /// <summary>MQTT 设备绑定。</summary>
    public IReadOnlyList<MqttBinding> MqttBindings { get; init; } = [];

    /// <summary>对外公布的连接信息。</summary>
    public required RunConnectionInfo ConnectionInfo { get; init; }

    private volatile bool _writeAllowed = true;

    /// <summary>
    /// 实例级写开关。关掉时整个实例只读：Modbus 拒写，MQTT 命令主题拒发。
    /// </summary>
    /// <remarks>
    /// 只读工位是给「多组学生共看一份设备」用的：凭据照发，程序照连，
    /// 但谁都改不动执行器。写权限不能只压在界面按钮上，要在协议层挡住。
    /// </remarks>
    public bool WriteAllowed
    {
        get => _writeAllowed;
        set => _writeAllowed = value;
    }

    /// <summary>提交一条点位写入。点位值立即生效，设备在下一个仿真步反应。</summary>
    public void EnqueueWrite(string componentId, string tagName, double value, string source) =>
        Engine.EnqueueWrite(new TagWriteCommand(componentId, tagName, value, source));

    /// <summary>查找点位定义。</summary>
    public Tag? FindTag(string componentId, string tagName) =>
        Engine.TryGetTag(componentId, tagName, out var tag) ? tag : null;

    /// <summary>读取点位当前值。</summary>
    public bool TryGetTagValue(string componentId, string tagName, out double value) =>
        Engine.TryGetTagValue(componentId, tagName, out value);

    /// <summary>点位值变化事件。</summary>
    public event Action<TagState>? TagChanged;

    /// <summary>记录一条日志。</summary>
    public void Log(string level, string message) => Engine.Log(RunId, level, message);

    /// <summary>把引擎的点位变化事件转发出去。</summary>
    internal void ForwardTagChanged(TagState state) => TagChanged?.Invoke(state);
}
