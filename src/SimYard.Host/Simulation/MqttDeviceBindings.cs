using SimYard.Protocols.Abstractions;

namespace SimYard.Host.Simulation;

/// <summary>温室场景中可接入 MQTT 的设备清单。组件 Id 即设备 Id。</summary>
internal static class MqttDeviceBindings
{
    /// <summary>默认设备绑定。</summary>
    public static IReadOnlyList<MqttBinding> Default { get; } =
    [
        new MqttBinding { ComponentId = "th", DeviceId = "th" },
        new MqttBinding { ComponentId = "fan", DeviceId = "fan" },
        new MqttBinding { ComponentId = "heater", DeviceId = "heater" },
        new MqttBinding { ComponentId = "shade", DeviceId = "shade" },
        new MqttBinding { ComponentId = "valve", DeviceId = "valve" },
        new MqttBinding { ComponentId = "lamp", DeviceId = "lamp" },
    ];
}
