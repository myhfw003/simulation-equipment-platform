namespace SimYard.Core;

/// <summary>
/// 设备类型的人工描述部分：显示名、分类与可调参数。
/// </summary>
/// <remarks>
/// <para>
/// 端口与点位不写在这里：它们由实际构建的组件推导，重复写一遍必然与实现走偏。
/// 这里只放机器推不出来的东西——给人看的名字、分类，以及参数的范围与说明。
/// </para>
/// <para>
/// 参数是设备作者的约定，平台不猜：不同厂商的同一类设备，参数名与取值范围都可能不同。
/// </para>
/// </remarks>
public sealed class DeviceTypeSpec
{
    /// <summary>显示名。界面与文档里用它，不用类型名。</summary>
    public string DisplayName { get; init; } = string.Empty;

    /// <summary>分类：传感器 / 执行器 / 过程 / 其他。界面按它分组。</summary>
    public string Category { get; init; } = "其他";

    /// <summary>
    /// 短名。场景展开时用它派生组件 Id（<c>th</c>、<c>th2</c>），
    /// 组件 Id 会出现在点表与 MQTT 主题里，要短、要认得出。
    /// </summary>
    public string ShortName { get; init; } = string.Empty;

    /// <summary>厂商。设备档案的一部分，空表示通用型设备。</summary>
    public string Manufacturer { get; init; } = string.Empty;

    /// <summary>型号。设备档案的一部分，空表示通用型设备。</summary>
    public string Model { get; init; } = string.Empty;

    /// <summary>可调参数。顺序即界面上的顺序。</summary>
    public IReadOnlyList<DeviceParameterDescriptor> Parameters { get; init; } = [];

    /// <summary>校准入口。顺序即界面上的顺序。</summary>
    public IReadOnlyList<DeviceCalibrationDescriptor> Calibrations { get; init; } = [];

    /// <summary>接线端子。顺序即界面上的顺序。</summary>
    public IReadOnlyList<DeviceWireDescriptor> Wires { get; init; } = [];
}

/// <summary>
/// 设备类型的一个接线端子：接到哪种组件的哪个端口。
/// </summary>
/// <remarks>
/// 接线方向由端口自身声明的方向决定，不需要在这里重复写：
/// 设备的端口是输入，则从对端流向设备；设备的端口是输出，则从设备流向对端。
/// </remarks>
/// <param name="PeerType">对端组件的类型。过程对象与执行器都按类型区分。</param>
/// <param name="PeerPort">对端端口名。</param>
/// <param name="DevicePort">设备自己的端口名。</param>
public sealed record DeviceWireDescriptor(string PeerType, string PeerPort, string DevicePort);

/// <summary>
/// 设备类型的一个校准入口：一个可校准点位，以及承载校准偏差的组件参数。
/// </summary>
/// <remarks>
/// 校准按点位分别声明，因为不同点位的单位不同：温度是 ℃，湿度是 %RH，光照是 lx。
/// 用一个全局标量表达不了多量纲设备。
/// <para>
/// <see cref="StdDev"/> 与 <see cref="Limit"/> 描述「同型号个体之间的差异」：
/// 每台设备的校准偏差从标准差为 <see cref="StdDev"/> 的正态分布中取，并截断到
/// <see cref="Limit"/>。取值为 0 表示该类型不做个体差异。
/// </para>
/// </remarks>
public sealed record DeviceCalibrationDescriptor(
    string PointName,
    string ParameterName,
    string Unit,
    double StdDev,
    double Limit);

/// <remarks>
/// 参数值一律是数值：模板里的组件参数按数值存，界面、模板 JSON 与设备读取用的是同一份。
/// 枚举参数的选项因此必须能写成数字（如 <c>["0", "1"]</c>），这样选项与参数值一一对应，
/// 不会出现「界面上选的是 on，模板里存的是下标」这种错位。
/// </remarks>
public static class DeviceParameter
{
    /// <summary>数值参数。</summary>
    public static DeviceParameterDescriptor Number(
        string name,
        string displayName,
        double defaultValue,
        string unit = "",
        double? min = null,
        double? max = null,
        string description = "") =>
        new(name, displayName, DeviceParameterKind.Number, unit, defaultValue, null, min, max, [], description);

    /// <summary>枚举参数。</summary>
    /// <param name="name">参数名。</param>
    /// <param name="displayName">显示名。</param>
    /// <param name="options">可选值。每一项都必须能写成数字。</param>
    /// <param name="defaultIndex">默认选项的下标。取到的选项文本才是对外的默认值。</param>
    /// <param name="description">说明。</param>
    public static DeviceParameterDescriptor Choice(
        string name,
        string displayName,
        IReadOnlyList<string> options,
        int defaultIndex = 0,
        string description = "")
    {
        if (defaultIndex < 0 || defaultIndex >= options.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(defaultIndex), defaultIndex, $"枚举参数 {name} 的默认下标超出选项范围。");
        }

        foreach (string option in options)
        {
            if (!double.TryParse(option, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double value)
                || !double.IsFinite(value))
            {
                throw new ArgumentException(
                    $"枚举参数 {name} 的选项必须是数字（模板里的参数按数值存）：{option}。", nameof(options));
            }
        }

        return new(name, displayName, DeviceParameterKind.Enum, "", null, options[defaultIndex],
            null, null, options, description);
    }
}
