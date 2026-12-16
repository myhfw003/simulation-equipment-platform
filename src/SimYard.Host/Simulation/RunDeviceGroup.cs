namespace SimYard.Host.Simulation;

/// <summary>运行实例里的一个设备组。</summary>
/// <param name="UnitId">站号。</param>
/// <param name="Writable">是否可写。</param>
/// <param name="Devices">组内的设备。</param>
public sealed record RunDeviceGroup(
    int UnitId,
    bool Writable,
    IReadOnlyList<RunDevice> Devices);

/// <summary>运行实例里的一台设备。</summary>
/// <param name="ComponentId">场景内的组件 Id。</param>
/// <param name="SerialNumber">序列号。</param>
/// <param name="DisplayName">显示名。</param>
/// <param name="Type">设备类型名。</param>
/// <param name="Manufacturer">厂商。</param>
/// <param name="Model">型号。</param>
public sealed record RunDevice(
    string ComponentId,
    string SerialNumber,
    string DisplayName,
    string Type,
    string Manufacturer,
    string Model);
