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
}
