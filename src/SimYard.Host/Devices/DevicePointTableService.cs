using SimYard.Host.Contracts;
using SimYard.Protocols.Abstractions;
using SimYard.Storage;
using SimYard.Scenes;

namespace SimYard.Host.Devices;

/// <summary>
/// 学生视角的点表：自己的设备分到哪个站号、每个量在哪个寄存器。
/// </summary>
/// <remarks>
/// 点表与运行实例用的是同一套装配逻辑：地址分配器是唯一真源，
/// 讲义上印的地址与平台实际地址必然一致。
/// </remarks>
public sealed class DevicePointTableService(DeviceGroupService groups)
{
    /// <summary>
    /// 列出某个学生的设备与点表。
    /// </summary>
    /// <param name="ownerId">学生登录名。</param>
    /// <param name="sharedLimit">共享设备最多纳入几台。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task<IReadOnlyList<MyDeviceDto>> BuildAsync(
        string ownerId,
        int sharedLimit,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<AssembledDeviceGroupInput> assembled = await groups.BuildAsync(
            ownerId, sharedLimit, null, cancellationToken);

        if (assembled.Count == 0)
        {
            return [];
        }

        // 点表只依赖组内的设备与排序键，不依赖场景本身。
        // 这里借默认温室场景当底板只为让装配器跑通，产出的绑定与实际运行一致。
        AssembledScene scene = DeviceSceneAssembler.Append(
            GreenhouseTemplate.CreateDefault(),
            assembled.Select(group => group.Input).ToList(),
            DeviceLibraryService.Types);

        List<MyDeviceDto> devices = [];
        foreach (AssembledDeviceGroupInput group in assembled)
        {
            AssembledDeviceGroup? bound = scene.Groups.FirstOrDefault(item => item.UnitId == group.Input.UnitId);
            if (bound is null)
            {
                continue;
            }

            foreach (DeviceAssemblyItem item in group.Input.Devices)
            {
                IReadOnlyList<DevicePointDto> points = bound.Bindings
                    .Where(binding => binding.ComponentId == item.ComponentId)
                    .Select(binding => new DevicePointDto(
                        binding.ComponentId,
                        binding.TagName,
                        DisplayName(item.Tags, binding.TagName),
                        Unit(item.Tags, binding.TagName),
                        DataType(item.Tags, binding.TagName),
                        Access(item.Tags, binding.TagName),
                        binding.Area.ToString(),
                        binding.DisplayAddress,
                        WordCount(item.Tags, binding.TagName),
                        Scale(item.Tags, binding.TagName),
                        Offset(item.Tags, binding.TagName)))
                    .ToList();

                DeviceInstanceRow? copy = group.Copies
                    .FirstOrDefault(row => row.SerialNumber == item.SerialNumber);

                devices.Add(new MyDeviceDto(
                    copy?.Id ?? 0,
                    item.SerialNumber,
                    copy?.DisplayName ?? item.ComponentId,
                    item.Type,
                    copy?.Manufacturer ?? string.Empty,
                    copy?.Model ?? string.Empty,
                    !group.Input.Writable,
                    group.Input.UnitId,
                    points));
            }
        }

        return devices;
    }

    private static string DisplayName(IReadOnlyList<Core.DeviceTagDescriptor> tags, string tagName) =>
        tags.FirstOrDefault(tag => tag.Name == tagName)?.DisplayName ?? tagName;

    private static string Unit(IReadOnlyList<Core.DeviceTagDescriptor> tags, string tagName) =>
        tags.FirstOrDefault(tag => tag.Name == tagName)?.Unit ?? string.Empty;

    private static string DataType(IReadOnlyList<Core.DeviceTagDescriptor> tags, string tagName) =>
        tags.FirstOrDefault(tag => tag.Name == tagName)?.DataType ?? string.Empty;

    private static string Access(IReadOnlyList<Core.DeviceTagDescriptor> tags, string tagName) =>
        tags.FirstOrDefault(tag => tag.Name == tagName)?.Access ?? string.Empty;

    private static int WordCount(IReadOnlyList<Core.DeviceTagDescriptor> tags, string tagName)
    {
        Core.DeviceTagDescriptor? tag = tags.FirstOrDefault(item => item.Name == tagName);
        if (tag is null)
        {
            return 1;
        }

        return Enum.TryParse<Core.DataType>(tag.DataType, out Core.DataType dataType)
            ? RegisterBinding.WordCount(dataType)
            : 1;
    }

    private static double Scale(IReadOnlyList<Core.DeviceTagDescriptor> tags, string tagName) =>
        tags.FirstOrDefault(tag => tag.Name == tagName)?.Scale ?? 1;

    private static double Offset(IReadOnlyList<Core.DeviceTagDescriptor> tags, string tagName) =>
        tags.FirstOrDefault(tag => tag.Name == tagName)?.Offset ?? 0;
}
