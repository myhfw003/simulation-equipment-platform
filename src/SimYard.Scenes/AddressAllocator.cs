using SimYard.Core;
using SimYard.Protocols.Abstractions;

namespace SimYard.Scenes;

/// <summary>参与地址分配的一台设备。</summary>
public sealed record DevicePointPlan
{
    /// <summary>场景内的组件 Id。</summary>
    public required string ComponentId { get; init; }

    /// <summary>
    /// 排序键。同一设备组内按它排序决定地址先后。
    /// </summary>
    /// <remarks>
    /// 地址必须可重算：给定同一组设备与同一套排序键，算出来的地址要一模一样。
    /// 因此排序键不能是数据库的自增顺序，得用设备自己的身份（如序列号）。
    /// </remarks>
    public required string SortKey { get; init; }

    /// <summary>该设备的点位。顺序即段内地址顺序。</summary>
    public required IReadOnlyList<DeviceTagDescriptor> Tags { get; init; }
}

/// <summary>
/// 寄存器地址段分配器。
/// </summary>
/// <remarks>
/// <para>
/// 一个设备组共用一个站号，组内多台设备靠寄存器地址区分。分配器给每台设备
/// 一段连续地址：同一台设备的多字点位（如 float32 占两个字）不会跨设备拆开。
/// </para>
/// <para>
/// 地址分配只依赖「设备清单 + 排序键 + 点位定义」，不依赖数据库的插入顺序，
/// 因此同一份设备清单任何时候算出来的地址都一样——讲义上印的地址与平台一致。
/// </para>
/// </remarks>
public static class AddressAllocator
{
    /// <summary>
    /// 给一批设备分配寄存器地址。
    /// </summary>
    /// <param name="plans">设备清单。</param>
    /// <param name="addressBase">地址基准。1 表示学生看到的 40001 记法。</param>
    /// <exception cref="SceneValidationException">设备重复或点位定义不合法时。</exception>
    public static IReadOnlyList<RegisterBinding> Allocate(
        IReadOnlyList<DevicePointPlan> plans,
        int addressBase = 1)
    {
        ArgumentNullException.ThrowIfNull(plans);
        if (addressBase is not (0 or 1))
        {
            throw new ArgumentOutOfRangeException(nameof(addressBase), addressBase, "地址基准只能是 0 或 1。");
        }

        List<DevicePointPlan> ordered = [.. plans.OrderBy(plan => plan.SortKey, StringComparer.Ordinal)];
        HashSet<string> componentIds = new(StringComparer.Ordinal);
        HashSet<string> sortKeys = new(StringComparer.Ordinal);

        // 两个区各自的地址计数。线圈与保持寄存器的地址空间本来就分开。
        int coilAddress = 0;
        int holdingAddress = 0;
        List<RegisterBinding> bindings = [];

        foreach (DevicePointPlan plan in ordered)
        {
            if (!componentIds.Add(plan.ComponentId))
            {
                throw new SceneValidationException($"设备 {plan.ComponentId} 在同一组里出现了两次。");
            }

            if (!sortKeys.Add(plan.SortKey))
            {
                throw new SceneValidationException($"设备排序键重复：{plan.SortKey}。");
            }

            foreach (DeviceTagDescriptor tag in plan.Tags)
            {
                if (!Enum.TryParse(tag.DataType, ignoreCase: true, out DataType dataType))
                {
                    throw new SceneValidationException(
                        $"设备 {plan.ComponentId} 的点位 {tag.Name} 的数据类型无法识别：{tag.DataType}。");
                }

                // 布尔点位放线圈区，其余放保持寄存器区。与既有温室布局一致：
                // 风扇启停在 00001，温度在 40001。
                bool isBit = dataType == DataType.Bool;
                RegisterArea area = isBit ? RegisterArea.Coil : RegisterArea.HoldingRegister;
                int width = isBit ? 1 : RegisterBinding.WordCount(dataType);

                int start = area == RegisterArea.Coil ? coilAddress : holdingAddress;
                if (area == RegisterArea.Coil)
                {
                    coilAddress += width;
                }
                else
                {
                    holdingAddress += width;
                }

                bindings.Add(new RegisterBinding
                {
                    ComponentId = plan.ComponentId,
                    TagName = tag.Name,
                    Area = area,
                    StartAddress = checked((ushort)start),
                    ByteOrder = ByteOrder.ABCD,
                    AddressBase = addressBase,
                });
            }
        }

        return bindings;
    }
}
