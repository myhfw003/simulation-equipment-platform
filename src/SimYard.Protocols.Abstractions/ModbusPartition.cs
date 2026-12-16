namespace SimYard.Protocols.Abstractions;

/// <summary>
/// Modbus 接入分区：一个站号下的设备集合。
/// </summary>
/// <remarks>
/// <para>
/// 站号是 Modbus 从站的地址，一个字节（0~255）。同一套服务里可以挂多个从站，
/// 学生程序在请求里写明跟几号说话，只有那个从站应答。
/// </para>
/// <para>
/// 一个分区对应一个「设备组」：学生分到的一整套设备共用一个站号，组内多台设备
/// 用寄存器地址区分。共享的未指派设备占用 248~255 段，且不可写。
/// </para>
/// </remarks>
public sealed record ModbusPartition
{
    /// <summary>站号（从站地址）。1~247 给被指派的设备组，248~255 给共享只读设备。</summary>
    public required int UnitId { get; init; }

    /// <summary>该分区下的寄存器绑定。地址空间独立于其它分区。</summary>
    public required IReadOnlyList<RegisterBinding> Bindings { get; init; }

    /// <summary>
    /// 是否允许写入。
    /// </summary>
    /// <remarks>
    /// 共享设备分区为 false，服务端对这些分区强制拒绝写请求。
    /// Modbus 报文里没有登录信息，站号就是写权限的凭据。
    /// </remarks>
    public bool Writable { get; init; } = true;
}
