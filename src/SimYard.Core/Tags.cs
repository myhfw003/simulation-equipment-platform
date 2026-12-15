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

/// <summary>点位的语义角色。区分「测出来的」与「人给的」，故障注入只作用于测量值。</summary>
public enum TagSemantic
{
    /// <summary>测量值：设备根据环境算出来的读数。漂移、噪声、断线等故障作用在这一类上。</summary>
    Measurement,

    /// <summary>给定值：外部写入的目标值。设备跟随它，故障不作用。</summary>
    Setpoint,

    /// <summary>状态量：启停、模式、故障标志等离散状态。</summary>
    Status,

    /// <summary>质量量：描述其它点位可信程度的质量戳。</summary>
    Quality,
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

    /// <summary>
    /// 点位的语义角色。不显式指定时按读写方向推断：可写的是给定值，其余是测量值。
    /// </summary>
    /// <remarks>
    /// 状态量与质量量要显式声明。它们同样是只读的，默认推断会把它们当成测量值，
    /// 故障就可能落在「质量戳自己身上」。
    /// </remarks>
    public TagSemantic? Semantic { get; init; }

    /// <summary>实际生效的语义角色。</summary>
    public TagSemantic EffectiveSemantic => Semantic
        ?? (Access == TagAccess.Write ? TagSemantic.Setpoint : TagSemantic.Measurement);

    /// <summary>该点位是否为可施加故障的测量值。</summary>
    public bool IsMeasurement => EffectiveSemantic == TagSemantic.Measurement;

    /// <summary>该点位是否为质量镜像点。镜像点由内核自动同步，不该由设备自己写。</summary>
    public bool IsQualityMirror => EffectiveSemantic == TagSemantic.Quality;

    /// <summary>
    /// 质量镜像的目标点位名（同一组件内）。
    /// </summary>
    /// <remarks>
    /// 有些仪表把质量做成一个独立的数值点，好让寄存器客户端能读到。
    /// 内核替设备维护这个点：目标点位的质量变了，它跟着变。
    /// 设备类型因此不必各自实现一遍质量同步，也不会出现两边不一致。
    /// </remarks>
    public string? QualityMirrorOf { get; init; }

    /// <summary>工程单位。</summary>
    public string Unit { get; init; } = string.Empty;
}
