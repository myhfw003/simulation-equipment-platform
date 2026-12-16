namespace SimYard.Protocols.Abstractions;

/// <summary>一个虚拟设备与 MQTT 主题的绑定关系。</summary>
public sealed record MqttBinding
{
    /// <summary>所属组件 Id。</summary>
    public required string ComponentId { get; init; }

    /// <summary>设备标识，用于拼接主题。</summary>
    public required string DeviceId { get; init; }

    /// <summary>
    /// 设备组（站号）。0 表示没有分组。
    /// </summary>
    /// <remarks>
    /// 有分组时主题带上组号，不同组的学生互不可见；
    /// 共享设备占用高位组号，命令主题在服务端拒发。
    /// </remarks>
    public int GroupId { get; init; }

    /// <summary>是否接受命令。共享设备为 false。</summary>
    public bool Writable { get; init; } = true;

    /// <summary>遥测主题模板，占位符 {run} 与 {device}。</summary>
    public string TelemetryTopicTemplate { get; init; } = "sim/{run}/{device}/telemetry";

    /// <summary>命令主题模板。</summary>
    public string CommandTopicTemplate { get; init; } = "sim/{run}/{device}/command";

    /// <summary>状态主题模板。</summary>
    public string StatusTopicTemplate { get; init; } = "sim/{run}/{device}/status";

    /// <summary>
    /// 生成设备组内的绑定。主题带上站号，组与组之间互不可见。
    /// </summary>
    /// <param name="componentId">组件 Id。</param>
    /// <param name="deviceId">设备标识。</param>
    /// <param name="unitId">站号。</param>
    /// <param name="writable">是否接受命令。</param>
    public static MqttBinding ForGroup(string componentId, string deviceId, int unitId, bool writable) => new()
    {
        ComponentId = componentId,
        DeviceId = deviceId,
        GroupId = unitId,
        Writable = writable,
        TelemetryTopicTemplate = $"sim/{{run}}/g{unitId}/{{device}}/telemetry",
        CommandTopicTemplate = $"sim/{{run}}/g{unitId}/{{device}}/command",
        StatusTopicTemplate = $"sim/{{run}}/g{unitId}/{{device}}/status",
    };

    /// <summary>设备组的主题前缀。Broker 用它判断哪些前缀只读。</summary>
    public string GroupTopicPrefix(string runId) =>
        $"sim/{runId}/g{GroupId}";

    /// <summary>用当前实例和设备标识展开主题，设备客户端和接线单共用。</summary>
    public string ExpandTopic(string template, string runId) => template
        .Replace("{run}", runId, StringComparison.Ordinal)
        .Replace("{device}", DeviceId, StringComparison.Ordinal);
}
