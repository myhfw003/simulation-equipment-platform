namespace SimYard.Storage;

/// <summary>来自仿真器或学生的单条证据；相对时间由宿主按已推进的仿真步数计算。</summary>
public sealed record ExperimentSignal(string Kind, string TagId, double ElapsedSeconds);

public sealed record ExperimentAttempt(
    string RunId, string StudentUserName, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, int ObservationCount,
    bool Interrupted);

/// <summary>Observations 是学生上报；Events 是教师可见的仿真器事实，两者不能互相替代。</summary>
public sealed record ExperimentDetails(
    string RunId, string StudentUserName, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, int ObservationCount,
    IReadOnlyList<ExperimentSignal> Observations, IReadOnlyList<ExperimentSignal> Events, bool Interrupted);

public sealed class ExperimentConflictException(string message) : InvalidOperationException(message);

internal sealed class ExperimentAttemptRow
{
    public required string RunId { get; init; }
    public required int LessonId { get; init; }
    public required int StudentAccountId { get; init; }
    public LessonRecipient Recipient { get; private set; } = null!;
    // 保留领取时的登录名供复盘。改名后旧名可能被复用，归属必须按 StudentAccountId 判断。
    public required string StudentUserName { get; init; }
    public required DateTime StartedUtc { get; init; }
    public DateTime? EndedUtc { get; private set; }
    public bool Interrupted { get; private set; }
    public int LastSequence { get; private set; }
    public List<ExperimentSignalRow> Signals { get; } = [];
}

internal sealed class ExperimentSignalRow
{
    public required string RunId { get; init; }
    // 两个来源共用写入序号。查重按写入顺序找最近的上报；复盘先排仿真时间，同一时刻再按序号排。
    public required int Sequence { get; init; }
    public required bool IsServerEvent { get; init; }
    public required string Kind { get; init; }
    public required string TagId { get; init; }
    public required double ElapsedSeconds { get; init; }
}
