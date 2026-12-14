namespace SimYard.Host.Contracts;

/// <summary>指定已存在的学生登录名；未选模板时，使用首课的 A/B 接线方案或 heat 诊断实验。</summary>
public sealed record PublishLessonRequest(
    string Title,
    string[] StudentUserNames,
    string? Instructions = null,
    int? SceneTemplateId = null,
    string? ProbeMap = null);

/// <summary>发布后的实验版本。只带请求者自己的有效实例，不含名单、场景正文或连接凭据。</summary>
public sealed record LessonDto(
    int Id,
    string Title,
    string Instructions,
    string OwnerId,
    string SnapshotHash,
    DateTimeOffset PublishedAt,
    string? RunId,
    string? ExperimentKind = null);

/// <summary>在原实例未停止的情况下重复领取，沿用同一个实例。</summary>
public sealed record LessonClaimDto(int LessonId, string RunId, string SnapshotHash, bool Reused);

/// <summary>学生只上报所观察到的现象和探头；时间来自已推进的服务端仿真。</summary>
public sealed record ObservationRequest(string Kind, string TagId);
