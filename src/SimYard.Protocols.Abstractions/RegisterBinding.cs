using SimYard.Core;

namespace SimYard.Protocols.Abstractions;

/// <summary>Modbus 寄存器区。</summary>
public enum RegisterArea
{
    /// <summary>线圈（0x 区，00001 记法）。</summary>
    Coil,

    /// <summary>离散输入（1x 区，10001 记法）。</summary>
    DiscreteInput,

    /// <summary>输入寄存器（3x 区，30001 记法）。</summary>
    InputRegister,

    /// <summary>保持寄存器（4x 区，40001 记法）。</summary>
    HoldingRegister,
}

/// <summary>多字节数据的字节序。ABCD 表示高位字节在前、字在前。</summary>
public enum ByteOrder
{
    /// <summary>ABCD：字节与字均为大端。</summary>
    ABCD,

    /// <summary>BADC：字内字节交换，字序不变。</summary>
    BADC,

    /// <summary>CDAB：字序交换，字内大端。</summary>
    CDAB,

    /// <summary>DCBA：字序与字节序都交换。</summary>
    DCBA,
}

/// <summary>
/// 一个点位与 Modbus 寄存器的绑定关系。
/// </summary>
/// <remarks>
/// 点位的数据类型与量程换算定义在 <see cref="Core.Tag"/> 上，绑定只描述「放在哪、怎么排」。
/// </remarks>
public sealed record RegisterBinding
{
    /// <summary>所属组件 Id。</summary>
    public required string ComponentId { get; init; }

    /// <summary>点位名。</summary>
    public required string TagName { get; init; }

    /// <summary>寄存器区。</summary>
    public required RegisterArea Area { get; init; }

    /// <summary>起始地址，协议报文里的 0 基地址。</summary>
    public required ushort StartAddress { get; init; }

    /// <summary>字节序。</summary>
    public ByteOrder ByteOrder { get; init; } = ByteOrder.ABCD;

    /// <summary>
    /// 地址基准。1 表示学生看到的 40001 记法（协议地址 0 显示为 40001），
    /// 0 表示 0 基记法（协议地址 0 显示为 40000）。
    /// </summary>
    public int AddressBase { get; init; } = 1;

    /// <summary>该区域的起始偏移，用于换算成 40001 / 30001 这类记法。</summary>
    public static int AreaOffset(RegisterArea area) => area switch
    {
        RegisterArea.Coil => 0,
        RegisterArea.DiscreteInput => 10000,
        RegisterArea.InputRegister => 30000,
        RegisterArea.HoldingRegister => 40000,
        _ => throw new ArgumentOutOfRangeException(nameof(area)),
    };

    /// <summary>按本绑定约定显示给学生看的地址。</summary>
    public int DisplayAddress => AreaOffset(Area) + StartAddress + AddressBase;

    /// <summary>映射跨越的协议地址数：寄存器区以字计，位区的布尔点占一位。</summary>
    public static int WordCount(DataType type) => type switch
    {
        DataType.Bool or DataType.Int16 or DataType.UInt16 => 1,
        DataType.Int32 or DataType.UInt32 or DataType.Float32 => 2,
        DataType.Float64 => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };
}
