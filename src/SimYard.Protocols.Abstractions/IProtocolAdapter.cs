namespace SimYard.Protocols.Abstractions;

/// <summary>协议适配器。一个运行实例可以同时挂多个适配器（如 Modbus + MQTT）。</summary>
public interface IProtocolAdapter : IAsyncDisposable
{
    /// <summary>协议标识，如 <c>modbus-tcp</c>、<c>mqtt</c>。</summary>
    string ProtocolId { get; }

    /// <summary>为运行实例启动协议服务端。</summary>
    Task StartAsync(RunContext run, CancellationToken cancellationToken);

    /// <summary>停止协议服务端并释放端口等资源。</summary>
    Task StopAsync(CancellationToken cancellationToken);
}
