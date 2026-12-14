namespace SimYard.Host.Contracts;

/// <summary>运行实例摘要。</summary>
/// <param name="Id">实例 Id。</param>
/// <param name="Name">实例名称。</param>
/// <param name="State">状态，如 Running / Paused / Stopped。</param>
/// <param name="CreatedAt">创建时间。</param>
public sealed record RunSummary(string Id, string Name, string State, DateTimeOffset CreatedAt);

/// <summary>点位当前值。</summary>
/// <param name="ComponentId">组件 Id。</param>
/// <param name="TagName">点位名。</param>
/// <param name="Value">工程值。</param>
/// <param name="Quality">质量戳。</param>
/// <param name="Timestamp">仿真时刻。</param>
public sealed record TagValueDto(
    string ComponentId,
    string TagName,
    double Value,
    string Quality,
    DateTimeOffset Timestamp);

/// <summary>连接信息。</summary>
/// <param name="Host">服务器地址。</param>
/// <param name="Port">Modbus TCP 端口。</param>
/// <param name="UnitId">Modbus 单元号。</param>
/// <param name="MqttHost">MQTT 服务器地址。</param>
/// <param name="MqttPort">MQTT 端口。</param>
/// <param name="MqttUserName">MQTT 用户名。</param>
/// <param name="MqttPassword">MQTT 密码。</param>
/// <param name="MqttTopicPrefix">可访问的主题前缀。</param>
public sealed record ConnectionInfoDto(
    string Host,
    int Port,
    int UnitId,
    string MqttHost,
    int MqttPort,
    string? MqttUserName,
    string? MqttPassword,
    string MqttTopicPrefix);
