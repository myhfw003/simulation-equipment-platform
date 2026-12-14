namespace SimYard.Protocols.Abstractions;

/// <summary>运行实例对外公布的连接信息，直接展示给学生。</summary>
public sealed record RunConnectionInfo
{
    /// <summary>服务器地址。</summary>
    public string Host { get; init; } = "127.0.0.1";

    /// <summary>
    /// Modbus TCP 端口。端口在实例创建时就分配好，但默认不监听；
    /// 激活时若发现端口被占，会换一个并更新这里。
    /// </summary>
    public int Port { get; set; }

    /// <summary>Modbus 单元号。</summary>
    public int UnitId { get; init; } = 1;

    /// <summary>MQTT 服务器地址。</summary>
    public string MqttHost { get; init; } = "127.0.0.1";

    /// <summary>MQTT 端口。</summary>
    public int MqttPort { get; init; } = 1883;

    /// <summary>MQTT 用户名。</summary>
    public string? MqttUserName { get; init; }

    /// <summary>MQTT 密码。</summary>
    public string? MqttPassword { get; init; }

    /// <summary>该实例可访问的 MQTT 主题前缀。</summary>
    public string MqttTopicPrefix { get; init; } = string.Empty;
}
