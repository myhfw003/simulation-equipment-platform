using SimYard.Core;

namespace SimYard.Protocols.Abstractions;

/// <summary>Modbus 寄存器区。</summary>
public enum RegisterArea
{
    /// <summary>线圈（0x 区，1xxxx 记法）。</summary>
    Coil,

    /// <summary>离散输入（1x 区，10001 记法）。</summary>
    DiscreteInput,

    /// <summary>保持寄存器（3x 区，40001 记法）。</summary>
    HoldingRegister,

    /// <summary>输入寄存器（4x 区，30001 记法）。</summary>
    InputRegister,
}

/// <summary>多字节数据的字节序。</summary>
public enum ByteOrder
{
    /// <summary>ABCD：高位字节在前，字内大端。</summary>
    ABCD,

    /// <summary>BADC：字节交换，字内大端。</summary>
    BADC,

    /// <summary>CDAB：字交换，字内小端。</summary>
    CDAB,

    /// <summary>DCBA：全字节倒序。</summary>
    DCBA,
}

/// <summary>一个点位与 Modbus 寄存器的绑定关系。</summary>
public sealed record RegisterBinding
{
    /// <summary>所属组件 Id。</summary>
    public required string ComponentId { get; init; }

    /// <summary>点位名。</summary>
    public required string TagName { get; init; }

    /// <summary>寄存器区。</summary>
    public required RegisterArea Area { get; init; }

    /// <summary>起始地址（协议里的 0 基地址）。</summary>
    public required ushort StartAddress { get; init; }

    /// <summary>数据类型。</summary>
    public DataType DataType { get; init; } = DataType.UInt16;

    /// <summary>字节序。</summary>
    public ByteOrder ByteOrder { get; init; } = ByteOrder.ABCD;

    /// <summary>地址基准：1 表示学生看到的 40001 记法，0 表示直接用 0 基地址。</summary>
    public int AddressBase { get; init; } = 1;
}
