using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.ModbusTcp;

/// <summary>
/// 共享从站上的一个站号：它指向的实例与接入规则。
/// </summary>
/// <remarks>
/// 网关端口模式下，一个监听端口上挂多个站号，每个站号对应一个运行实例。
/// 准入按（来源 IP，站号）判定：同一个客户端连接可以访问它获准的站号，未获准的站号不回任何字节。
/// </remarks>
public sealed class ModbusStation
{
    /// <summary>站号，1–247。同一端口上不能重复。</summary>
    public int UnitId { get; init; }

    /// <summary>站号所属的运行上下文（实例的引擎、写开关、日志都从它来）。</summary>
    public required RunContext Run { get; init; }

    /// <summary>接入规则所属的实例。协议层不关心实例实现，只持有回调。</summary>
    public required IModbusStationAccess Access { get; init; }
}

/// <summary>站号的接入控制。共享端口时由宿主按来源 IP 与站号判定，单实例监听时也沿用同一套。</summary>
public interface IModbusStationAccess
{
    /// <summary>这条连接（来源 IP）此刻是否可以访问这个站号。</summary>
    bool IsAllowed(string ipAddress);

    /// <summary>请求计数：获准访问的来源发来一条请求（宿主按连接计数判断是否空闲）。</summary>
    void OnRequest();

    /// <summary>连接结束时调用一次，与首次 <see cref="OnRequest"/> 配对，用于把请求计数归零。</summary>
    void OnClosed();
}
