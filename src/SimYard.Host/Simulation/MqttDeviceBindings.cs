using SimYard.Core.Engine;
using SimYard.Protocols.Abstractions;

namespace SimYard.Host.Simulation;

/// <summary>每个有点位的组件对应一个 MQTT 设备，纯过程组件不建立连接。</summary>
internal static class MqttDeviceBindings
{
    public static IReadOnlyList<MqttBinding> For(SimulationEngine engine) =>
        engine.Snapshot()
            .Select(tag => tag.ComponentId)
            .Distinct(StringComparer.Ordinal)
            .Select(id => new MqttBinding { ComponentId = id, DeviceId = id })
            .ToArray();

    /// <summary>
    /// 场景原有组件的绑定。设备组里的组件要单独绑定（主题带站号），这里要排除掉。
    /// </summary>
    /// <param name="engine">仿真内核。</param>
    /// <param name="excluded">排除的组件 Id，通常是设备组里的设备。</param>
    public static IReadOnlyList<MqttBinding> For(
        SimulationEngine engine,
        IReadOnlyCollection<string> excluded)
    {
        HashSet<string> skip = new(excluded, StringComparer.Ordinal);
        return engine.Snapshot()
            .Select(tag => tag.ComponentId)
            .Distinct(StringComparer.Ordinal)
            .Where(id => !skip.Contains(id))
            .Select(id => new MqttBinding { ComponentId = id, DeviceId = id })
            .ToArray();
    }

    /// <summary>
    /// 设备组里设备的绑定：主题带上站号，组与组之间互不可见。
    /// </summary>
    /// <param name="groups">设备组。</param>
    public static IReadOnlyList<MqttBinding> ForGroups(IReadOnlyList<RunDeviceGroup> groups)
    {
        List<MqttBinding> bindings = [];
        foreach (RunDeviceGroup group in groups)
        {
            foreach (RunDevice device in group.Devices)
            {
                bindings.Add(MqttBinding.ForGroup(
                    device.ComponentId, device.ComponentId, group.UnitId, group.Writable));
            }
        }

        return bindings;
    }
}
