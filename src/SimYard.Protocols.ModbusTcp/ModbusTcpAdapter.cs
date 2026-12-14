using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.ModbusTcp;

/// <summary>
/// Modbus TCP 从站适配器。平台作为从站（Slave），学生程序作为主站（Master）。
/// </summary>
/// <remarks>
/// M0 实现范围：功能码 03 / 04 / 05 / 06，寄存器映射（地址基准、字节序、量程换算），
/// 单实例固定端口，异常响应 0x01 / 0x02 / 0x03。
/// </remarks>
public sealed class ModbusTcpAdapter : IProtocolAdapter
{
    /// <inheritdoc />
    public string ProtocolId => "modbus-tcp";

    /// <inheritdoc />
    public Task StartAsync(RunContext run, CancellationToken cancellationToken) =>
        throw new NotImplementedException("M0 里程碑实现：Modbus TCP 从站。");

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
