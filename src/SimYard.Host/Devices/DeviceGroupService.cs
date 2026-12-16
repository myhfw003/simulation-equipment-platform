using SimYard.Core;
using SimYard.Host.Contracts;
using SimYard.Host.Devices;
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
    private static IReadOnlyList<DeviceAssemblyItem> ToItems(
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

            items.Add(new DeviceAssemblyItem
            {
                ComponentId = $"{groupPrefix}{index++:D3}",
                Type = row.Type,
                // 排序键用序列号：设备的身份，与数据库顺序无关，地址才可重算。
                SortKey = row.SerialNumber,
                SerialNumber = row.SerialNumber,
                Parameters = DeviceLibraryService.ParseParameters(row.ParametersJson),
                Tags = type.Tags,
            });
        }

        return items;
    }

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
