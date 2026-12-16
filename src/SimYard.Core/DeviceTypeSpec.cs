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

    /// <summary>可调参数。顺序即界面上的顺序。</summary>
    public IReadOnlyList<DeviceParameterDescriptor> Parameters { get; init; } = [];

    /// <summary>
    /// 是否是兼容旧模板保留的类型名。
    /// </summary>
    /// <remarks>
    /// 设备改名时，旧类型名继续留在注册表里：已保存的模板与已发布的课次快照
    /// 里存的就是旧名字，直接不认会让这些模板立刻构建失败。
    /// 旧类型仍会出现在设备目录里，但界面上标成「旧名」，提示新模板不要再用。
    /// </remarks>
    public bool IsLegacy { get; init; }
}

/// <summary>便捷构造参数描述。</summary>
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
