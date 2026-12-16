using SimYard.Host.Simulation;
using SimYard.Protocols.Abstractions;
using SimYard.Scenes;
using SimYard.Storage;

namespace SimYard.Host.Devices;

/// <summary>
/// 把设备组接到场景上：一处装配，两处复用（学生自建实例与课次领取）。
/// </summary>
public static class DeviceSceneComposer
{
    /// <summary>
    /// 在场景模板上追加设备组，并算出 Modbus 分区与设备组元数据。
    /// </summary>
    /// <param name="template">场景模板。会被就地修改，调用方要自己留副本。</param>
    /// <param name="groups">设备组。</param>
    /// <returns>组装结果。</returns>
    public static (SceneTemplate Template, IReadOnlyList<ModbusPartition> Partitions,
        IReadOnlyList<RunDeviceGroup> DeviceGroups) Compose(
        SceneTemplate template,
        IReadOnlyList<AssembledDeviceGroupInput> groups)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(groups);

        if (groups.Count == 0)
        {
            return (template, [], []);
        }

        AssembledScene assembled = DeviceSceneAssembler.Append(
            template,
            groups.Select(group => group.Input).ToList(),
            DeviceLibraryService.Types);

        List<ModbusPartition> partitions = assembled.Groups
            .Select(group => new ModbusPartition
            {
                UnitId = group.UnitId,
                Bindings = group.Bindings,
                Writable = group.Writable,
            })
            .ToList();

        List<RunDeviceGroup> deviceGroups = [];
        foreach (AssembledDeviceGroupInput group in groups)
        {
            AssembledDeviceGroup? bound = assembled.Groups.FirstOrDefault(item => item.UnitId == group.Input.UnitId);
            if (bound is null)
            {
                continue;
            }

            List<RunDevice> devices = [];
            foreach (DeviceAssemblyItem item in group.Input.Devices)
            {
                DeviceInstanceRow? copy = group.Copies
                    .FirstOrDefault(row => row.SerialNumber == item.SerialNumber);
                devices.Add(new RunDevice(
                    item.ComponentId,
                    item.SerialNumber,
                    copy?.DisplayName ?? item.ComponentId,
                    item.Type,
                    copy?.Manufacturer ?? string.Empty,
                    copy?.Model ?? string.Empty));
            }

            deviceGroups.Add(new RunDeviceGroup(group.Input.UnitId, group.Input.Writable, devices));
        }

        return (assembled.Template, partitions, deviceGroups);
    }
}
