using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace SimYard.Storage;

/// <summary>一次领取的记录。谁领的、领到哪个实例、什么时候结束的。</summary>
/// <param name="StudentUserName">学生登录名。</param>
/// <param name="RunId">实例 Id。</param>
/// <param name="EndedAt">结束时刻。还没结束为 null。</param>
/// <param name="Interrupted">是否被中断（宿主退出或写入失败）。</param>
public sealed record ClassroomClaim(
    string StudentUserName, string RunId, DateTimeOffset? EndedAt, bool Interrupted);

/// <summary>一个运行对应一次尝试。只存已发生事件和学生主动标注，不存凭据或未来的事件脚本。</summary>
public sealed class ExperimentLedger(AppDbContext database)
{
    public const int MaxObservations = 100;
    private DbSet<ExperimentAttemptRow> Attempts => database.Set<ExperimentAttemptRow>();
    private DbSet<ExperimentSignalRow> Signals => database.Set<ExperimentSignalRow>();

    /// <summary>在宿主的领取事务内调用；尝试必须对应已发布的版本和名单中的稳定学生主键。</summary>
    public async Task StartAsync(
        string runId, int lessonId, string owner, string snapshotHash, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        if (runId.Length > 64)
        {
            throw new ArgumentException("运行编号过长。", nameof(runId));
        }

        var recipient = await database.Set<LessonRecipient>()
            .Where(item => item.PublicationId == lessonId
                && item.Publication.SnapshotHash == snapshotHash && item.Student.IsActive
                && item.Student.Role == UserRole.Student && item.Student.UserName == owner)
            .Select(item => new { item.StudentAccountId, item.Student.UserName })
            .SingleOrDefaultAsync(cancellationToken);
        if (recipient is null || recipient.UserName != owner)
        {
            throw new KeyNotFoundException("找不到已分配的实验版本。");
        }

        ExperimentAttemptRow? prior = await Attempts.AsNoTracking()
            .SingleOrDefaultAsync(item => item.RunId == runId, cancellationToken);
        if (prior is not null)
        {
            if (prior.LessonId == lessonId && prior.StudentAccountId == recipient.StudentAccountId && prior.EndedUtc is null)
            {
                return;
            }

            throw new ExperimentConflictException("运行编号已用于另一次实验。");
        }

        Attempts.Add(new ExperimentAttemptRow
        {
            RunId = runId,
            LessonId = lessonId,
            StudentAccountId = recipient.StudentAccountId,
            StudentUserName = recipient.UserName,
            StartedUtc = DateTime.UtcNow,
        });
        await database.SaveChangesAsync(cancellationToken);
    }

    public Task EndAsync(string runId, CancellationToken cancellationToken = default) =>
        CloseAsync(Attempts.Where(item => item.RunId == runId), false, cancellationToken);

    public Task MarkInterruptedAsync(string runId, CancellationToken cancellationToken = default) =>
        CloseAsync(Attempts.Where(item => item.RunId == runId), true, cancellationToken);

    /// <summary>单宿主启动、尚未接收新请求时调用。结束时间表示发现中断的时间，不是已知的最后仿真时刻。</summary>
    /// <remarks>运行实例只在内存中，重启后无法续跑。表里没有宿主租约，多宿主共库时全表收尾会误关其他进程仍在运行的尝试。</remarks>
    public Task CloseInterruptedAsync(CancellationToken cancellationToken = default) =>
        CloseAsync(Attempts, true, cancellationToken);

    private static Task CloseAsync(
        IQueryable<ExperimentAttemptRow> rows, bool interrupted, CancellationToken cancellationToken)
    {
        DateTime now = DateTime.UtcNow;
        return rows.Where(item => item.EndedUtc == null)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.EndedUtc, now)
                .SetProperty(item => item.Interrupted, interrupted), cancellationToken);
    }

    /// <summary>仅由引擎事件回调调用。时间是实际事件的仿真偏移，不预写计划值。</summary>
    public Task AppendEventAsync(
        string runId, string kind, string tagId, double elapsedSeconds, CancellationToken cancellationToken = default) =>
        AppendAsync(runId, null, new(kind, tagId, elapsedSeconds), cancellationToken);

    /// <summary>宿主从已认证身份和服务端仿真时钟补全参数，学生只能选择观察种类和点位。</summary>
    public Task<ExperimentSignal> ReportAsync(
        string runId, string owner, string kind, string tagId, double elapsedSeconds,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        return AppendAsync(runId, owner, new(kind, tagId, elapsedSeconds), cancellationToken);
    }

    // 内容由实验定义和冻结点表校验；此处不耦合特定设备、场景或报警字典。
    internal static bool IsToken(string? value) => value is { Length: > 0 and <= 32 }
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    private static bool IsPoint(string? value)
    {
        if (value is null || value.Length > 128 || value.Any(c => c is '/' or '+' or '#' || char.IsControl(c)))
        {
            return false;
        }

        int separator = value.IndexOf('.');
        return separator > 0 && !string.IsNullOrWhiteSpace(value[..separator])
            && !string.IsNullOrWhiteSpace(value[(separator + 1)..]);
    }

    private async Task<ExperimentSignal> AppendAsync(
        string runId, string? reporter, ExperimentSignal signal, CancellationToken cancellationToken)
    {
        if (!IsToken(signal.Kind) || !IsPoint(signal.TagId)
            || !double.IsFinite(signal.ElapsedSeconds) || signal.ElapsedSeconds < 0)
        {
            throw new ArgumentException("实验事件标识、点位或仿真时刻无效。");
        }

        // 来源由调用入口决定：只有引擎回调传 null。即使 Kind、点位和时刻都相同，
        // 学生标注也不能证明仿真事件发生过，或证明其程序确实通过协议读到了该值。
        bool server = reporter is null;
        IQueryable<ExperimentAttemptRow> target = Attempts.Where(item => item.RunId == runId);
        if (!server)
        {
            Actor? actor = await ResolveAsync(reporter!, cancellationToken);
            if (actor?.Role != UserRole.Student)
            {
                throw new KeyNotFoundException();
            }

            target = target.Where(item => item.StudentAccountId == actor.Id);
        }

        // 宿主回调和上报请求用不同 DbContext。事务内先更新同一尝试行，让数据库串行化
        // 序号分配、查重和计数，停止也更新这行。提前返回时事务未提交，占用的序号随之回滚。
        await using IDbContextTransaction transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        int changed = await target.Where(item => item.EndedUtc == null)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.LastSequence, item => item.LastSequence + 1),
                cancellationToken);
        if (changed == 0)
        {
            if (!await target.AnyAsync(cancellationToken))
            {
                throw new KeyNotFoundException();
            }

            throw new ExperimentConflictException("本次实验已结束。");
        }

        IQueryable<ExperimentSignalRow> stream = Signals.AsNoTracking()
            .Where(item => item.RunId == runId && item.IsServerEvent == server);
        IQueryable<ExperimentSignalRow> sameTag = stream.Where(item => item.TagId == signal.TagId);
        // 仿真器重投只按完全相同的事件去重。学生同一点连续同动作保留首次时间；
        // 同一点改报其他动作后再报原动作算新记录。没有请求 ID，无法识别跨状态迟到的重试。
        ExperimentSignalRow? prior = server
            ? await sameTag.FirstOrDefaultAsync(item => item.Kind == signal.Kind
                && item.ElapsedSeconds == signal.ElapsedSeconds, cancellationToken)
            : await sameTag.OrderByDescending(item => item.Sequence).FirstOrDefaultAsync(cancellationToken);
        if (prior?.Kind == signal.Kind)
        {
            return ToSignal(prior);
        }

        // 先查重再限额：满额时仍能取回刚才的上报，学生用尽额度也不影响引擎写入。
        if (!server && await stream.CountAsync(cancellationToken) >= MaxObservations)
        {
            throw new ExperimentConflictException($"本次实验最多上报 {MaxObservations} 条观察。");
        }

        Signals.Add(new ExperimentSignalRow
        {
            RunId = runId,
            Sequence = await target.Select(item => item.LastSequence).SingleAsync(cancellationToken),
            IsServerEvent = server,
            Kind = signal.Kind,
            TagId = signal.TagId,
            ElapsedSeconds = signal.ElapsedSeconds,
        });
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return signal;
    }

    /// <summary>
    /// 某课次下每个学生的领取记录：领没领、什么时候结束的。
    /// </summary>
    /// <remarks>
    /// 课堂总览靠它区分「还在跑」「已交卷」和「没领」。领取记录与课次是否带实验类型无关。
    /// </remarks>
    public async Task<IReadOnlyList<ClassroomClaim>> ListClaimsAsync(
        int lessonId, CancellationToken cancellationToken = default) =>
        await Attempts.AsNoTracking()
            .Where(item => item.LessonId == lessonId)
            .OrderBy(item => item.StudentUserName)
            .Select(item => new ClassroomClaim(item.StudentUserName, item.RunId,
                EndTime(item.EndedUtc), item.Interrupted))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ExperimentAttempt>> ListAsync(
        int lessonId, string viewer, CancellationToken cancellationToken = default)
    {
        Actor? actor = await ResolveAsync(viewer, cancellationToken);
        if (actor is null)
        {
            return [];
        }

        return await VisibleTo(lessonId, actor)
            .OrderByDescending(item => item.StartedUtc).ThenBy(item => item.RunId)
            .Select(item => new ExperimentAttempt(item.RunId, item.StudentUserName,
                Utc(item.StartedUtc), EndTime(item.EndedUtc),
                item.Signals.Count(signal => !signal.IsServerEvent), item.Interrupted))
            .ToListAsync(cancellationToken);
    }

    public async Task<ExperimentDetails?> ReadAsync(
        int lessonId, string runId, string viewer, CancellationToken cancellationToken = default)
    {
        Actor? actor = await ResolveAsync(viewer, cancellationToken);
        if (actor is null)
        {
            return null;
        }

        bool publisher = actor.Role is UserRole.Teacher or UserRole.Admin;
        ExperimentAttemptRow? attempt = await VisibleTo(lessonId, actor)
            .Include(item => item.Signals.Where(signal => publisher || !signal.IsServerEvent))
            .SingleOrDefaultAsync(item => item.RunId == runId, cancellationToken);
        if (attempt is null)
        {
            return null;
        }

        ExperimentSignal[] Stream(bool server) => attempt.Signals.Where(item => item.IsServerEvent == server)
            .OrderBy(item => item.ElapsedSeconds).ThenBy(item => item.Sequence).Select(ToSignal).ToArray();
        ExperimentSignal[] observations = Stream(false);
        return new ExperimentDetails(runId, attempt.StudentUserName, Utc(attempt.StartedUtc),
            EndTime(attempt.EndedUtc), observations.Length, observations, publisher ? Stream(true) : [], attempt.Interrupted);
    }

    private sealed record Actor(int Id, UserRole Role, string UserName);

    private async Task<Actor?> ResolveAsync(string name, CancellationToken cancellationToken)
    {
        Actor? actor = await database.Users.Where(user => user.UserName == name && user.IsActive)
            .Select(user => new Actor(user.Id, user.Role, user.UserName)).SingleOrDefaultAsync(cancellationToken);
        return actor?.UserName == name ? actor : null;
    }

    private IQueryable<ExperimentAttemptRow> VisibleTo(int lessonId, Actor actor) =>
        Attempts.AsNoTracking().Where(item => item.LessonId == lessonId &&
            ((actor.Role == UserRole.Student && item.StudentAccountId == actor.Id)
                || ((actor.Role == UserRole.Teacher || actor.Role == UserRole.Admin)
                    && item.Recipient.Publication.OwnerAccountId == actor.Id)));

    private static ExperimentSignal ToSignal(ExperimentSignalRow item) => new(item.Kind, item.TagId, item.ElapsedSeconds);
    private static DateTimeOffset Utc(DateTime time) => new(DateTime.SpecifyKind(time, DateTimeKind.Utc));
    private static DateTimeOffset? EndTime(DateTime? time) => time.HasValue ? Utc(time.Value) : null;
}
