namespace SimYard.Core;

/// <summary>
/// 设备类型的元数据。描述这类设备有哪些端口、哪些点位、哪些可调参数。
/// </summary>
/// <remarks>
/// <para>
/// 这份描述是前端画布与参数表单的依据。没有它，每加一种设备就要在前端硬编码一份，
/// 设备一多就会漏改、乱套。
/// </para>
/// <para>
/// 元数据由实际构建的组件推导，不是另写一份：端口取自组件实例，点位取自引擎里已声明的点位。
/// 这样设备改了端口或点位，元数据自动跟着变，不会出现两处不一致。
/// </para>
/// </remarks>
public sealed record DeviceTypeDescriptor(
    string Type,
    string DisplayName,
    string Category,
    IReadOnlyList<DevicePortDescriptor> Ports,
    IReadOnlyList<DeviceTagDescriptor> Tags,
    IReadOnlyList<DeviceParameterDescriptor> Parameters,
    string Manufacturer = "",
    string Model = "")
{
    /// <summary>校准入口。空集合的默认值不能写成位置参数：<c>[]</c> 不是编译期常量。</summary>
    public IReadOnlyList<DeviceCalibrationDescriptor> Calibrations { get; init; } = [];

    /// <summary>短名。场景展开时用它派生组件 Id。</summary>
    public string ShortName { get; init; } = string.Empty;

    /// <summary>接线端子。</summary>
    public IReadOnlyList<DeviceWireDescriptor> Wires { get; init; } = [];
}

/// <summary>设备的一个端口。</summary>
/// <param name="Name">端口名。</param>
/// <param name="Direction">方向。</param>
/// <param name="Kind">数据类别。</param>
public sealed record DevicePortDescriptor(string Name, string Direction, string Kind);

/// <summary>设备的一个点位。</summary>
/// <param name="Name">点位名。</param>
/// <param name="DisplayName">显示名。</param>
/// <param name="Semantic">语义角色：测量 / 给定 / 状态 / 质量。</param>
/// <param name="Access">读写方向。</param>
/// <param name="DataType">协议上的数据类型。</param>
/// <param name="Unit">工程单位。</param>
/// <param name="Min">量程下限。</param>
/// <param name="Max">量程上限。</param>
/// <param name="Scale">换算系数。</param>
/// <param name="Offset">换算偏置。</param>
public sealed record DeviceTagDescriptor(
    string Name,
    string DisplayName,
    string Semantic,
    string Access,
    string DataType,
    string Unit,
    double Min,
    double Max,
    double Scale,
    double Offset);

/// <summary>设备的一个可调参数。</summary>
/// <param name="Name">参数名。</param>
/// <param name="DisplayName">显示名。</param>
/// <param name="Kind">参数类型：数值 / 枚举 / 文本。</param>
/// <param name="Unit">单位。</param>
/// <param name="DefaultNumber">数值参数的默认值。枚举与文本参数为 <c>null</c>。</param>
/// <param name="DefaultText">枚举与文本参数的默认值。数值参数为 <c>null</c>。</param>
/// <param name="Min">下限，<c>null</c> 表示不限。</param>
/// <param name="Max">上限，<c>null</c> 表示不限。</param>
/// <param name="Options">枚举可选值。</param>
/// <param name="Description">说明。写给用这个模板的人看。</param>
/// <remarks>
/// 默认值按类型分开表达，不让同一个字段在不同类型下含义不同：
/// 数值看 <c>DefaultNumber</c>，枚举与文本看 <c>DefaultText</c>。
/// 枚举的默认值是选项本身，不是选项下标——下标在前端是没有意义的中间量。
/// </remarks>
public sealed record DeviceParameterDescriptor(
    string Name,
    string DisplayName,
    string Kind,
    string Unit,
    double? DefaultNumber,
    string? DefaultText,
    double? Min,
    double? Max,
    IReadOnlyList<string> Options,
    string Description);

/// <summary>参数类型。数值参数用 <c>number</c>，枚举用 <c>enum</c>。</summary>
/// <remarks>
/// 只有这两种：模板里的组件参数按数值存，枚举的选项因此必须能写成数字。
/// </remarks>
public static class DeviceParameterKind
{
    /// <summary>数值参数。</summary>
    public const string Number = "number";

    /// <summary>枚举参数。</summary>
    public const string Enum = "enum";
}
