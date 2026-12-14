using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.Mqtt;

/// <summary>
/// MQTT 适配器。内置 Broker，虚拟设备以客户端身份接入。
/// </summary>
/// <remarks>
/// M1 实现范围：MQTTnet Server + 每设备一个客户端连接，遥测 / 命令 / LWT，
/// 每实例独立凭据与 Topic ACL。
/// </remarks>
public sealed class MqttAdapter : IProtocolAdapter
{
    /// <inheritdoc />
    public string ProtocolId => "mqtt";

    /// <inheritdoc />
    public Task StartAsync(RunContext run, CancellationToken cancellationToken) =>
        throw new NotImplementedException("M1 里程碑实现：MQTT Broker 与设备客户端。");

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
