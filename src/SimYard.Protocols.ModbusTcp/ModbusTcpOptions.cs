using System.Net;

namespace SimYard.Protocols.ModbusTcp;

/// <summary>Modbus TCP 从站的行为开关。</summary>
public sealed record ModbusTcpOptions
{
    /// <summary>从站监听地址。仅限本机的实例使用回环地址。</summary>
    public IPAddress BoundAddress { get; init; } = IPAddress.Any;

    /// <summary>单元号（从站地址）。</summary>
    public int UnitId { get; init; } = 1;

    /// <summary>是否响应所有单元号。不少真实仪表与网关就是这样。</summary>
    public bool RespondToAllUnitIds { get; init; }

    /// <summary>故障注入钩子（M1 实现）。</summary>
    public IModbusFaultInjector? FaultInjector { get; init; }

    /// <summary>
    /// 连接准入。参数是来源 IP，返回 false 表示拒绝这条连接。
    /// </summary>
    /// <remarks>
    /// 有了它才能实现「激活绑定 IP」：实例默认不监听，学生在 Web 上点激活
    /// 时记录自己的 IP，从站只接受这个 IP 的连接。Modbus 协议本身没有认证，
    /// 这层限制是平台能提供的隔离手段。
    /// </remarks>
    public Func<string, bool>? AuthorizeClient { get; init; }

    /// <summary>
    /// 连接通过准入后调用，参数是来源 IP。
    /// </summary>
    public Action<string>? OnClientConnected { get; init; }

    /// <summary>已准入的连接结束时调用，与 OnClientConnected 配对。</summary>
    public Action<string>? OnClientDisconnected { get; init; }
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
