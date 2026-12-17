namespace SimYard.Host.Contracts;

/// <summary>场景里设备的来源。</summary>
public static class SceneDeviceSource
{
    /// <summary>现场生成：按类型派生校准偏差与噪声种子，每台都不一样。</summary>
    public const string Generated = "Generated";

    /// <summary>取自库存：复制设备库里的母本，继承它的校准偏差与噪声种子。</summary>
    public const string Stock = "Stock";
}

/// <summary>场景里的一种设备。</summary>
/// <param name="Type">设备类型名。</param>
/// <param name="Count">这一种有多少台。</param>
/// <param name="Parameters">参数覆盖，应用于这一种的全部设备。</param>
/// <param name="Source">
/// 设备来源：<c>Generated</c> 现场按类型生成，<c>Stock</c> 取自设备库存并继承其个体特征。
/// </param>
public sealed record SceneDeviceItemDto(
    string Type,
    int Count,
    IReadOnlyDictionary<string, double>? Parameters = null,
    string Source = SceneDeviceSource.Generated);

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
    DateTimeOffset UpdatedAt);

/// <summary>保存场景的请求。</summary>
/// <param name="Name">场景名称。</param>
/// <param name="Description">用途说明。</param>
/// <param name="IsPublic">是否公开到场景库。</param>
/// <param name="ProcessType">过程底座类型，留空用默认温室。</param>
/// <param name="ProcessParameters">过程参数覆盖。</param>
/// <param name="Devices">设备清单。</param>
/// <param name="StartTime">仿真起始时刻。</param>
/// <param name="StepSeconds">仿真步长（秒）。</param>
public sealed record SceneSaveRequest(
    string Name,
    string? Description = null,
    bool? IsPublic = null,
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
    DateTimeOffset CreatedAt);
