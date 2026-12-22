using SimYard.Core;
using SimYard.Host.Contracts;
using SimYard.Host.Devices;
using SimYard.Host.Scenes;
using SimYard.Scenes;
using SimYard.Storage;

namespace SimYard.Host.Devices;

/// <summary>一个设备组的装配结果。</summary>
/// <param name="Input">装配输入。</param>
/// <param name="Copies">组内的设备母本。</param>
public sealed record AssembledDeviceGroupInput(DeviceGroupInput Input, IReadOnlyList<DeviceInstanceRow> Copies);

/// <summary>
/// 把母本组装成设备组：被指派的一组（可写）与共享的一组（只读）。
/// </summary>
/// <remarks>
/// 站号是设备在这次实验里的座位号，每次运行重新分配，不跟着设备走。
/// </remarks>
public sealed class DeviceGroupService(DeviceAssignmentRepository assignments)
{
    /// <summary>个人设备组的站号。</summary>
    public const int PersonalUnitId = 1;

    /// <summary>共享设备组的站号。落在只读段，服务端强制拒写。</summary>
    public const int SharedUnitId = 248;

    /// <summary>
    /// 为某个学生组装设备组。
    /// </summary>
    /// <param name="ownerId">学生登录名。</param>
    /// <param name="sharedLimit">共享设备最多纳入几台。</param>
    /// <param name="sharedInstanceIds">
    /// 学生点名要挂载的共享设备。留空表示挂共享池里的全部（仍受 sharedLimit 限制）；
    /// 非空时只挂这几台。
    /// </param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task<IReadOnlyList<AssembledDeviceGroupInput>> BuildAsync(
        string ownerId,
        int sharedLimit,
        IReadOnlyCollection<int>? sharedInstanceIds = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);

        IReadOnlyList<DeviceInstanceRow> assigned = await assignments.ListAssignedAsync(ownerId, cancellationToken);
        IReadOnlyList<DeviceInstanceRow> shared = sharedLimit > 0
            ? await assignments.ListSharedAsync(sharedLimit, cancellationToken)
            : [];

        if (sharedInstanceIds is { Count: > 0 })
        {
            // 学生点名了：只挂这几台，其余的共享设备不进这个实例。
            HashSet<int> picked = sharedInstanceIds.ToHashSet();
            shared = shared.Where(device => picked.Contains(device.Id)).ToList();
        }

        List<AssembledDeviceGroupInput> groups = [];

        if (assigned.Count > 0)
        {
            groups.Add(new AssembledDeviceGroupInput(
                new DeviceGroupInput(PersonalUnitId, true, ToItems(assigned, "p")),
                assigned));
        }

        if (shared.Count > 0)
        {
            groups.Add(new AssembledDeviceGroupInput(
                new DeviceGroupInput(SharedUnitId, false, ToItems(shared, "s")),
                shared));
        }

        return groups;
    }

    /// <summary>把设备母本转成装配输入。组件 Id 在全场景唯一，因此带上组前缀。</summary>
    public static IReadOnlyList<DeviceAssemblyItem> ToItems(
        IReadOnlyList<DeviceInstanceRow> devices,
        string groupPrefix)
    {
        List<DeviceAssemblyItem> items = [];
        int index = 0;
        foreach (DeviceInstanceRow row in devices)
        {
            DeviceTypeDescriptor? type = DeviceLibraryService.FindType(row.Type);
            if (type is null)
            {
                // 类型已下线：设备还在，但没法实例化。跳过它，不让整组装配失败。
                continue;
            }

            IReadOnlyDictionary<string, double> parameters = DeviceLibraryService.ParseParameters(row.ParametersJson);
            items.Add(new DeviceAssemblyItem
            {
                ComponentId = $"{groupPrefix}{index++:D3}",
                Type = row.Type,
                // 排序键用序列号：设备的身份，与数据库顺序无关，地址才可重算。
                SortKey = row.SerialNumber,
                SerialNumber = row.SerialNumber,
                Parameters = parameters,
                Tags = DeviceLibraryService.TagsFor(type, parameters),
            });
        }

        return items;
    }

    /// <summary>
    /// 把设备母本转成装配输入，组件 Id 用类型短名加序号：th、th2、th3。
    /// </summary>
    /// <param name="devices">设备母本，顺序即场景清单里的顺序。</param>
    /// <param name="typeCounters">
    /// 各类型已用到的序号，按短名计。同一个场景里同类型的设备连续编号，
    /// 所以组件 Id 一眼能看出是第几台。
    /// </param>
    /// <param name="groupIndex">在场景清单里是第几组（从 0 起）。</param>
    /// <remarks>
    /// 组件 Id 会出现在点表与 MQTT 主题里，<c>p003</c> 这种流水号谁也读不出来，
    /// <c>th2</c> 一眼就知道是第二支温湿度变送器。
    /// </remarks>
    public static IReadOnlyList<DeviceAssemblyItem> ToItemsByShortName(
        IReadOnlyList<DeviceInstanceRow> devices,
        Dictionary<string, int> typeCounters,
        int groupIndex)
    {
        List<DeviceAssemblyItem> items = [];
        for (int manifestIndex = 0; manifestIndex < devices.Count; manifestIndex++)
        {
            DeviceInstanceRow row = devices[manifestIndex];
            DeviceTypeDescriptor? type = DeviceLibraryService.FindType(row.Type);
            if (type is null)
            {
                // 类型下线了：场景清单里的设备展开不了。跳过它会让组内序号错位，
                // 后面的剧本故障会落到别的设备上，所以直接报出来让人改场景。
                throw new SceneException($"设备类型 {row.Type} 已下线，这个场景展开不了。");
            }

            string shortName = string.IsNullOrWhiteSpace(type.ShortName) ? type.Type : type.ShortName;
            int index = typeCounters.GetValueOrDefault(shortName) + 1;
            typeCounters[shortName] = index;

            IReadOnlyDictionary<string, double> parameters = DeviceLibraryService.ParseParameters(row.ParametersJson);
            items.Add(new DeviceAssemblyItem
            {
                ComponentId = index == 1 ? shortName : $"{shortName}{index}",
                Type = row.Type,
                // 排序键用清单位置：组序号 + 组内序号。地址因此按清单顺序排，
                // 与需求规格的默认点表一致；且与数据库顺序无关，可重算。
                SortKey = ManifestSortKey(groupIndex, manifestIndex),
                SerialNumber = row.SerialNumber,
                Parameters = parameters,
                // 点位随设备参数变化：温度探头打开 exposeQualityPoint 后会多出质量点，
                // 必须按这台设备自己的参数取点位，不能拿类型在默认参数下的静态清单。
                Tags = DeviceLibraryService.TagsFor(type, parameters),
            });
        }

        return items;
    }

    /// <summary>
    /// 清单位置转排序键。定长分段，序数比较即是清单顺序。
    /// </summary>
    /// <remarks>
    /// 不用序列号排序：序列号带型号前缀，跨类型比的是型号字母序，
    /// 清单里先写的温湿度会排到 CO₂ 后面去，与需求规格 §7.4 的默认点表对不上。
    /// </remarks>
    public static string ManifestSortKey(int groupIndex, int manifestIndex) =>
        $"{groupIndex:D3}:{manifestIndex:D4}";

    /// <summary>设备母本转成设备组的公共视图。</summary>
    public static DeviceSummary ToSummary(DeviceInstanceRow row, bool assignedToOwner) => new(
        row.Id,
        row.Type,
        row.DisplayName,
        row.SerialNumber,
        row.Manufacturer,
        row.Model,
        assignedToOwner ? "Assigned" : "Shared",
        row.OwnerId,
        row.Seed,
        DeviceLibraryService.ParseCalibration(row.CalibrationJson),
        row.CreatedAt);
}
