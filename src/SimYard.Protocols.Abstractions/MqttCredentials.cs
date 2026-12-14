namespace SimYard.Protocols.Abstractions;

/// <summary>MQTT 凭据。Broker 为每个运行实例发放一组，实例内的设备共用。</summary>
/// <param name="UserName">用户名。</param>
/// <param name="Password">密码。</param>
/// <param name="TopicPrefix">该实例可访问的主题前缀，形如 <c>sim/{runId}</c>。</param>
public sealed record MqttCredentials(string UserName, string Password, string TopicPrefix);
