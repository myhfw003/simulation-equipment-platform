namespace SimYard.Protocols.Abstractions;

/// <summary>一个虚拟设备与 MQTT 主题的绑定关系。</summary>
public sealed record MqttBinding
{
    /// <summary>所属组件 Id。</summary>
    public required string ComponentId { get; init; }

    /// <summary>设备标识，用于拼接主题。</summary>
    public required string DeviceId { get; init; }

    /// <summary>遥测主题模板，占位符 {run} 与 {device}。</summary>
    public string TelemetryTopicTemplate { get; init; } = "sim/{run}/{device}/telemetry";

    /// <summary>命令主题模板。</summary>
    public string CommandTopicTemplate { get; init; } = "sim/{run}/{device}/command";

    /// <summary>状态主题模板。</summary>
    public string StatusTopicTemplate { get; init; } = "sim/{run}/{device}/status";

    /// <summary>用当前实例和设备标识展开主题，设备客户端和接线单共用。</summary>
    public string ExpandTopic(string template, string runId) => template
        .Replace("{run}", runId, StringComparison.Ordinal)
        .Replace("{device}", DeviceId, StringComparison.Ordinal);
}
