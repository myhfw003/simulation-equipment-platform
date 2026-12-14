namespace SimYard.Core;

/// <summary>点位的读写方向。</summary>
public enum TagAccess
{
    Read,
    Write,
    ReadWrite,
}

/// <summary>点位在协议上的数据类型。</summary>
public enum DataType
{
    Bool,
    Int16,
    UInt16,
    Int32,
    UInt32,
    Float32,
    Float64,
}

/// <summary>点位质量。借鉴 OPC 质量码，供故障注入与上位机判断使用。</summary>
public enum TagQuality
{
    // 显式固定对外质量码，避免增添枚举时改变数值语义。
    Good = 0,
    Bad = 1,
    Uncertain = 2,
}

/// <summary>点位定义（静态元数据）。运行期的值与质量见 <see cref="Engine.TagState"/>。</summary>
public sealed class Tag
{
    /// <summary>点位名，在所属组件内唯一。</summary>
    public required string Name { get; init; }

    /// <summary>界面显示名。</summary>
    public string DisplayName { get; init; } = string.Empty;

    /// <summary>读写方向。</summary>
    public TagAccess Access { get; init; } = TagAccess.Read;

    /// <summary>协议上的数据类型。</summary>
    public DataType DataType { get; init; } = DataType.Float32;

    /// <summary>首次有效测量前的质量；需要预热或等待输入的传感器应声明为 Uncertain。</summary>
    public TagQuality InitialQuality { get; init; } = TagQuality.Good;

    /// <summary>工程量程下限。</summary>
    public double Min { get; init; } = double.MinValue;

    /// <summary>工程量程上限。</summary>
    public double Max { get; init; } = double.MaxValue;

    /// <summary>换算系数：原始值 = (工程值 - <see cref="Offset"/>) / <see cref="Scale"/>。</summary>
    public double Scale { get; init; } = 1.0;

    /// <summary>换算偏置。</summary>
    public double Offset { get; init; }

    /// <summary>工程单位。</summary>
    public string Unit { get; init; } = string.Empty;
}
