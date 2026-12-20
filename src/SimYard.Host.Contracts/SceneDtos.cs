namespace SimYard.Host.Contracts;

/// <summary>场景里设备的来源。</summary>
public static class SceneDeviceSource
{
    /// <summary>现场生成：按类型派生校准偏差与噪声种子，每台都不一样。</summary>
    public const string Generated = "Generated";

    /// <summary>取自库存：复制设备库里的母本，继承它的校准偏差与噪声种子。</summary>
    public const string Stock = "Stock";
}

/// <summary>场景里的一种设备，也就是一个设备组。</summary>
/// <param name="Type">设备类型名。</param>
/// <param name="Count">这一种有多少台。</param>
/// <param name="Parameters">参数覆盖，应用于这一种的全部设备。</param>
/// <param name="Source">
/// 设备来源：<c>Generated</c> 现场按类型生成，<c>Stock</c> 取自设备库存并继承其个体特征。
/// </param>
/// <param name="PerDevice">
/// 逐台参数覆盖：下标对应组内第几台（从 0 起）。同型号的设备可以有不同的校准与采样参数。
/// </param>
/// <param name="DisplayNames">
/// 逐台显示名：下标对应组内第几台（从 0 起）。留空则用自动生成的名字。
/// </param>
public sealed record SceneDeviceItemDto(
    string Type,
    int Count,
    IReadOnlyDictionary<string, double>? Parameters = null,
    string Source = SceneDeviceSource.Generated,
    IReadOnlyList<IReadOnlyDictionary<string, double>?>? PerDevice = null,
    IReadOnlyList<string?>? DisplayNames = null);

/// <summary>室外条件的模式。</summary>
public static class SceneOutdoorMode
{
    /// <summary>恒定：整个仿真过程中室外条件不变。</summary>
    public const string Constant = "constant";

    /// <summary>日变化：室外条件随一天的时间变化。</summary>
    public const string Diurnal = "diurnal";
}

/// <summary>场景的室外条件。</summary>
/// <param name="Mode">模式：<c>constant</c> 恒定，<c>diurnal</c> 日变化。</param>
/// <param name="Temperature">室外温度（℃）。</param>
/// <param name="Light">室外光照（lux）。</param>
/// <param name="Humidity">室外相对湿度（%）。</param>
/// <param name="Co2">室外 CO₂ 浓度（ppm）。</param>
public sealed record SceneOutdoorDto(
    string Mode = SceneOutdoorMode.Constant,
    double Temperature = 20,
    double Light = 60000,
    double Humidity = 60,
    double Co2 = 420);

/// <summary>剧本故障的一条声明。</summary>
/// <param name="GroupIndex">第几组（设备类型项），从 0 起。</param>
/// <param name="DeviceIndex">组内第几台，从 0 起。</param>
/// <param name="TagName">点位名，如 <c>temperature</c>。</param>
/// <param name="Kind">故障种类：<c>Offline</c> / <c>Stuck</c> / <c>Drift</c> / <c>Noise</c>。</param>
/// <param name="StartSeconds">生效时刻，仿真起点后的秒数。</param>
/// <param name="EndSeconds">失效时刻。留空表示一直生效。</param>
/// <param name="Magnitude">幅度。漂移为每秒偏差，噪声为标准差，其余种类忽略。</param>
/// <param name="Note">备注。写给看场景的人看，不参与仿真。</param>
/// <remarks>
/// 引用用「第几组第几台」，与设备名解耦：设备名是展开时才生成的，场景定义里不该出现它。
/// </remarks>
public sealed record SceneFaultDto(
    int GroupIndex,
    int DeviceIndex,
    string TagName,
    string Kind,
    double StartSeconds = 0,
    double? EndSeconds = null,
    double Magnitude = 0,
    string? Note = null);

/// <summary>一个场景。过程底座加若干种设备，各有不同数量。</summary>
/// <param name="Id">场景 Id。</param>
/// <param name="Name">场景名称。</param>
/// <param name="Description">用途说明。</param>
/// <param name="OwnerId">创建者登录名。</param>
/// <param name="IsPublic">是否公开。公开场景进场景库，人人可展开，只有作者能改。</param>
/// <param name="ProcessType">过程底座类型。</param>
/// <param name="ProcessParameters">过程参数覆盖。</param>
/// <param name="Devices">设备清单。</param>
/// <param name="StartTime">仿真起始时刻。</param>
/// <param name="StepSeconds">仿真步长（秒）。</param>
/// <param name="CreatedAt">创建时间。</param>
/// <param name="UpdatedAt">最后修改时间。</param>
/// <param name="Outdoor">室外条件。</param>
/// <param name="Faults">剧本故障。</param>
public sealed record SceneDto(
    int Id,
    string Name,
    string Description,
    string OwnerId,
    bool IsPublic,
    string ProcessType,
    IReadOnlyDictionary<string, double> ProcessParameters,
    IReadOnlyList<SceneDeviceItemDto> Devices,
    string StartTime,
    double StepSeconds,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    SceneOutdoorDto Outdoor,
    IReadOnlyList<SceneFaultDto> Faults);

/// <summary>保存场景的请求。</summary>
/// <param name="Name">场景名称。</param>
/// <param name="Description">用途说明。</param>
/// <param name="IsPublic">是否公开到场景库。</param>
/// <param name="ProcessType">过程底座类型，留空用默认温室。</param>
/// <param name="ProcessParameters">过程参数覆盖。</param>
/// <param name="Devices">设备清单。</param>
/// <param name="StartTime">仿真起始时刻。</param>
/// <param name="StepSeconds">仿真步长（秒）。</param>
/// <param name="Outdoor">室外条件。</param>
/// <param name="Faults">剧本故障。</param>
public sealed record SceneSaveRequest(
    string Name,
    string? Description = null,
    bool? IsPublic = null,
    string? ProcessType = null,
    IReadOnlyDictionary<string, double>? ProcessParameters = null,
    IReadOnlyList<SceneDeviceItemDto>? Devices = null,
    string? StartTime = null,
    double? StepSeconds = null,
    SceneOutdoorDto? Outdoor = null,
    IReadOnlyList<SceneFaultDto>? Faults = null);

/// <summary>展开场景的请求。</summary>
/// <param name="Name">实例名称，留空用场景名。</param>
/// <param name="Mode">使用方式：<c>Independent</c> 独立副本，<c>Shared</c> 共享一份。</param>
/// <param name="Persist">
/// 是否保留展开明细（设备实例、地址段）。默认保留；共享实例一律保留。
/// </param>
public sealed record InstantiateSceneRequest(string? Name = null, string? Mode = null, bool Persist = true, int Count = 1);

/// <summary>场景实例里的一台设备。</summary>
/// <param name="SerialNumber">序列号。</param>
/// <param name="Type">设备类型名。</param>
/// <param name="DisplayName">显示名。</param>
public sealed record SceneInstanceDeviceDto(
    string SerialNumber, string Type, string DisplayName);

/// <summary>展开明细里的一台设备占的一段地址。</summary>
/// <param name="Area">寄存器区：<c>holding</c> 或 <c>coil</c>。</param>
/// <param name="DisplayAddress">学生看到的起始地址，如 40001。</param>
/// <param name="WordCount">占用多少个字。</param>
public sealed record SceneAddressSegmentDto(string Area, int DisplayAddress, int WordCount);

/// <summary>
/// 展开明细里的一台设备。展开那一刻的快照：之后场景改了也不影响这里。
/// </summary>
/// <param name="SerialNumber">序列号。</param>
/// <param name="Type">设备类型名。</param>
/// <param name="DisplayName">显示名。</param>
/// <param name="ComponentId">场景内的组件 Id，如 <c>th</c>、<c>th2</c>。</param>
/// <param name="Manufacturer">厂商。</param>
/// <param name="Model">型号。</param>
/// <param name="UnitId">站号。</param>
/// <param name="AddressSegments">这台设备占的地址段。</param>
/// <param name="Calibration">校准偏差。</param>
/// <param name="Parameters">参数（含逐台覆盖）。</param>
public sealed record SceneInstanceDeviceDetailDto(
    string SerialNumber,
    string Type,
    string DisplayName,
    string ComponentId,
    string Manufacturer,
    string Model,
    int UnitId,
    IReadOnlyList<SceneAddressSegmentDto> AddressSegments,
    IReadOnlyDictionary<string, double> Calibration,
    IReadOnlyDictionary<string, double> Parameters);

/// <summary>共享实例的参与者。</summary>
/// <param name="UserName">登录名。</param>
/// <param name="DisplayName">显示名。</param>
public sealed record SceneParticipantDto(string UserName, string DisplayName);

/// <summary>生成邀请码的结果。邀请码明文只在这一次返回。</summary>
/// <param name="InstanceId">场景实例 Id。</param>
/// <param name="Code">邀请码。</param>
/// <param name="ParticipantCount">当前参与者人数。</param>
public sealed record SceneInviteDto(int InstanceId, string Code, int ParticipantCount);

/// <summary>凭邀请码加入共享实例。</summary>
/// <param name="Code">邀请码。</param>
public sealed record SceneJoinRequest(string Code);

/// <summary>一次展开的场景实例。</summary>
/// <param name="Id">实例 Id。</param>
/// <param name="SceneId">来源场景 Id。</param>
/// <param name="Name">实例名称。</param>
/// <param name="OwnerId">拥有者登录名。</param>
/// <param name="Mode">使用方式。</param>
/// <param name="RunId">运行实例 Id。</param>
/// <param name="Devices">展开出来的设备。</param>
/// <param name="Participants">共享实例的参与者。</param>
/// <param name="Running">运行实例是否还在跑。</param>
/// <param name="CreatedAt">创建时间。</param>
/// <param name="Detail">展开明细：设备实例与地址段。未保留时为空。</param>
/// <param name="DetailRetained">是否保留了展开明细。</param>
public sealed record SceneInstanceDto(
    int Id,
    int SceneId,
    string Name,
    string OwnerId,
    string Mode,
    string RunId,
    IReadOnlyList<SceneInstanceDeviceDto> Devices,
    IReadOnlyList<SceneParticipantDto> Participants,
    bool Running,
    DateTimeOffset CreatedAt,
    IReadOnlyList<SceneInstanceDeviceDetailDto> Detail,
    bool DetailRetained);

/// <summary>场景导出的一个场景：字段与保存请求同形，可直接 POST 回 /api/scenes 导入。</summary>
public sealed record SceneExportItem(
    string Name,
    string Description,
    bool IsPublic,
    string ProcessType,
    IReadOnlyDictionary<string, double> ProcessParameters,
    IReadOnlyList<SceneDeviceItemDto> Devices,
    string StartTime,
    double StepSeconds,
    SceneOutdoorDto Outdoor,
    IReadOnlyList<SceneFaultDto> Faults);

/// <summary>场景模板导出（备份用）。不含实例、账号与凭据。</summary>
/// <param name="SchemaVersion">导出格式版本。</param>
/// <param name="ExportedAt">导出时间（UTC）。</param>
/// <param name="Scenes">全部场景，含私有场景。</param>
public sealed record SceneExport(
    int SchemaVersion,
    DateTimeOffset ExportedAt,
    IReadOnlyList<SceneExportItem> Scenes)
{
    /// <summary>当前导出格式版本。</summary>
    public const int CurrentSchemaVersion = 1;
}
