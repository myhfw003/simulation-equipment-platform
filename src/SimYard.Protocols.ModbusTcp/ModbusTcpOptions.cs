namespace SimYard.Protocols.ModbusTcp;

/// <summary>Modbus TCP 从站的行为开关。</summary>
public sealed record ModbusTcpOptions
{
    /// <summary>单元号（从站地址）。</summary>
    public int UnitId { get; init; } = 1;

    /// <summary>是否响应所有单元号。不少真实仪表与网关就是这样。</summary>
    public bool RespondToAllUnitIds { get; init; }

    /// <summary>故障注入钩子（M1 实现）。</summary>
    public IModbusFaultInjector? FaultInjector { get; init; }
}

/// <summary>
/// Modbus 故障注入钩子。二期实现故障注入时的接入点，M0 不用配置。
/// </summary>
public interface IModbusFaultInjector
{
    /// <summary>返回 true 表示本次请求不响应，模拟超时。</summary>
    bool ShouldDrop(byte functionCode);

    /// <summary>响应前的额外延迟（毫秒），模拟慢速设备。</summary>
    int GetDelayMilliseconds(byte functionCode);

    /// <summary>强制返回的异常码；返回 null 表示按正常逻辑处理。</summary>
    byte? GetExceptionCode(byte functionCode);
}

/// <summary>不做任何故障注入。</summary>
public sealed class NoFaultInjector : IModbusFaultInjector
{
    /// <summary>共享实例。</summary>
    public static readonly NoFaultInjector Instance = new();

    public bool ShouldDrop(byte functionCode) => false;

    public int GetDelayMilliseconds(byte functionCode) => 0;

    public byte? GetExceptionCode(byte functionCode) => null;
}
