namespace SimYard.Host.Contracts;

/// <summary>场景里的一种设备。</summary>
/// <param name="Type">设备类型名。</param>
/// <param name="Count">这一种有多少台。</param>
/// <param name="Parameters">参数覆盖，应用于这一种的全部设备。</param>
public sealed record SceneDeviceItemDto(
    string Type,
    int Count,
    IReadOnlyDictionary<string, double>? Parameters = null);

/// <summary>一个场景。过程底座加若干种设备，各有不同数量。</summary>
/// <param name="Id">场景 Id。</param>
/// <param name="Name">场景名称。</param>
/// <param name="Description">用途说明。</param>
/// <param name="OwnerId">创建者登录名。</param>
/// <param name="ProcessType">过程底座类型。</param>
/// <param name="ProcessParameters">过程参数覆盖。</param>
/// <param name="Devices">设备清单。</param>
/// <param name="StartTime">仿真起始时刻。</param>
/// <param name="StepSeconds">仿真步长（秒）。</param>
/// <param name="CreatedAt">创建时间。</param>
/// <param name="UpdatedAt">最后修改时间。</param>
public sealed record SceneDto(
    int Id,
    string Name,
    string Description,
    string OwnerId,
    string ProcessType,
    IReadOnlyDictionary<string, double> ProcessParameters,
    IReadOnlyList<SceneDeviceItemDto> Devices,
    string StartTime,
    double StepSeconds,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>保存场景的请求。</summary>
/// <param name="Name">场景名称。</param>
/// <param name="Description">用途说明。</param>
/// <param name="ProcessType">过程底座类型，留空用默认温室。</param>
/// <param name="ProcessParameters">过程参数覆盖。</param>
/// <param name="Devices">设备清单。</param>
/// <param name="StartTime">仿真起始时刻。</param>
/// <param name="StepSeconds">仿真步长（秒）。</param>
public sealed record SceneSaveRequest(
    string Name,
    string? Description = null,
    string? ProcessType = null,
    IReadOnlyDictionary<string, double>? ProcessParameters = null,
    IReadOnlyList<SceneDeviceItemDto>? Devices = null,
    string? StartTime = null,
    double? StepSeconds = null);

/// <summary>展开场景的请求。</summary>
/// <param name="Name">实例名称，留空用场景名。</param>
/// <param name="Mode">使用方式：<c>Independent</c> 独立副本，<c>Shared</c> 共享一份。</param>
public sealed record InstantiateSceneRequest(string? Name = null, string? Mode = null);

/// <summary>场景实例里的一台设备。</summary>
/// <param name="SerialNumber">序列号。</param>
/// <param name="Type">设备类型名。</param>
/// <param name="DisplayName">显示名。</param>
public sealed record SceneInstanceDeviceDto(
    string SerialNumber, string Type, string DisplayName);

/// <summary>一次展开的场景实例。</summary>
/// <param name="Id">实例 Id。</param>
/// <param name="SceneId">来源场景 Id。</param>
/// <param name="Name">实例名称。</param>
/// <param name="OwnerId">拥有者登录名。</param>
/// <param name="Mode">使用方式。</param>
/// <param name="RunId">运行实例 Id。</param>
/// <param name="Devices">展开出来的设备。</param>
/// <param name="Running">运行实例是否还在跑。</param>
/// <param name="CreatedAt">创建时间。</param>
public sealed record SceneInstanceDto(
    int Id,
    int SceneId,
    string Name,
    string OwnerId,
    string Mode,
    string RunId,
    IReadOnlyList<SceneInstanceDeviceDto> Devices,
    bool Running,
    DateTimeOffset CreatedAt);
