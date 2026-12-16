using Microsoft.AspNetCore.Authorization;
using SimYard.Host.Contracts;
using SimYard.Host.Simulation;
using SimYard.Storage;

namespace SimYard.Host.Api;

/// <summary>
/// 课堂总览：教师一屏看到各组状态，批量发课与收尾。
/// </summary>
/// <remarks>
/// 只有教师与管理员可见。学生名单、课次状态与领取记录都属于课堂管理信息。
/// </remarks>
public static class ClassroomApi
{
    public static void MapClassroomEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/classroom")
            .RequireAuthorization(new AuthorizeAttribute
            {
                Roles = $"{UserRole.Teacher},{UserRole.Admin}",
            });
        group.MapGet("/", ListAsync);
        group.MapPost("/stop", StopAsync);
    }

    /// <summary>领取后多久还没激活就算异常。学生刚领时没连上是正常的。</summary>
    private const int DefaultNeverActivatedMinutes = 10;

    /// <summary>课堂总览：学生名册与各课次下每个学生的状态。</summary>
    private static async Task<IResult> ListAsync(
        HttpContext context,
        LessonPublicationService lessons,
        ExperimentLedger ledger,
        AccountService accounts,
        RunManager manager,
        IConfiguration configuration,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        // 领取后多久没激活算异常。学生刚领时没连上是正常的，给一段宽限。
        int neverActivatedMinutes = Math.Max(1,
            configuration.GetValue<int?>("Classroom:NeverActivatedMinutes") ?? DefaultNeverActivatedMinutes);
        string? teacher = CurrentUserResolver.Resolve(context);
        if (teacher is null)
        {
            return Results.Unauthorized();
        }

        IReadOnlyList<ClassroomLesson> published = await lessons.ListClassroomAsync(teacher, cancellationToken);
        IReadOnlyList<UserAccount> users = await accounts.ListAsync(cancellationToken);

        List<ClassroomStudentDto> students = users
            .Where(user => user.Role == UserRole.Student && user.IsActive)
            .OrderBy(user => user.DisplayName, StringComparer.Ordinal)
            .ThenBy(user => user.UserName, StringComparer.Ordinal)
            .Select(user => new ClassroomStudentDto(user.UserName, user.DisplayName))
            .ToList();

        // 教师能看全部实例：状态取自运行管理器，领取记录取自台账。
        IReadOnlyList<RunInstance> runs = manager.ListAll();
        DateTimeOffset now = clock.GetUtcNow();
        List<ClassroomWarningDto> warnings = [];

        // 配额是学生自己的属性，与课次无关：单独算一次。
        // 不这样算的话，配额已满的学生不在任何课次里就完全看不出来，
        // 而批量发课用的正是名册——这类学生恰恰是最该提前知道的。
        Dictionary<string, int> ownedRuns = new(StringComparer.Ordinal);
        foreach (RunInstance instance in runs)
        {
            ownedRuns[instance.OwnerId] = ownedRuns.GetValueOrDefault(instance.OwnerId) + 1;
        }

        foreach (string student in students.Select(item => item.UserName))
        {
            int owned = ownedRuns.GetValueOrDefault(student);
            if (owned >= manager.MaxRunsPerUser)
            {
                warnings.Add(new ClassroomWarningDto(
                    "quota-full", null, student, null,
                    $"该学生已有 {owned} 个运行实例，达上限 {manager.MaxRunsPerUser} 个，"
                    + "现在领取会失败。"));
            }
        }

        List<ClassroomLessonDto> lessonDtos = [];
        foreach (ClassroomLesson lesson in published)
        {
            IReadOnlyList<ClassroomClaim> claims = await ledger.ListClaimsAsync(lesson.Id, cancellationToken);
            List<ClassroomAssignmentDto> assignments = [];
            foreach (string student in lesson.Students)
            {
                ClassroomClaim? claim = claims.FirstOrDefault(item => item.StudentUserName == student);
                RunInstance? run = runs.FirstOrDefault(item =>
                    item.LessonId == lesson.Id && item.OwnerId.Equals(student, StringComparison.Ordinal));

                string? state = run?.State.ToString()
                    ?? (claim is null ? null : claim.EndedAt is null ? "领取中" : "已结束");

                List<string> codes = [];
                List<ClassroomWarningDto> rowWarnings = [];
                void Warn(string code, string? runId, string text)
                {
                    codes.Add(code);
                    rowWarnings.Add(new ClassroomWarningDto(code, lesson.Title, student, runId, text));
                }

                if (run is not null && !run.IsActivated)
                {
                    if (run.LastDeactivatedAt is DateTimeOffset revokedAt)
                    {
                        // 曾连上、后又断开：空闲超时被撤销激活，实例还占着端口与配额。
                        Warn("idle-timeout", run.Id,
                            $"{Minutes(now - revokedAt)} 分钟前连接空闲超时，已自动撤销激活；"
                            + "实例仍占着端口与配额，可以收尾释放。");
                    }
                    else if (now - run.CreatedAt >= TimeSpan.FromMinutes(neverActivatedMinutes))
                    {
                        // 从未激活：仿真钟还没启动，MQTT 推的还是未推进的冻结值。
                        Warn("never-activated", run.Id,
                            $"领取后 {Minutes(now - run.CreatedAt)} 分钟仍未激活 Modbus："
                            + "仿真时钟还没启动，MQTT 推的是未推进的冻结值。");
                    }
                }

                if (claim?.Interrupted == true)
                {
                    Warn("interrupted", claim?.RunId ?? run?.Id,
                        "上次领取被中断（服务重启或进程异常退出），证据按原尝试保留。");
                }

                // 配额已满：这个学生在这个课次里还没领，领取会失败。
                // 顶层已经按学生报过一次，这里只标到行上，不重复出一条课次级提示。
                if (claim is null && ownedRuns.GetValueOrDefault(student) >= manager.MaxRunsPerUser)
                {
                    codes.Add("quota-full");
                }

                assignments.Add(new ClassroomAssignmentDto(
                    student, claim is not null, claim?.RunId ?? run?.Id, state,
                    claim?.EndedAt, claim?.Interrupted ?? false, codes));
                warnings.AddRange(rowWarnings);
            }

            lessonDtos.Add(new ClassroomLessonDto(
                lesson.Id, lesson.Title, lesson.SnapshotHash, lesson.PublishedAt,
                lesson.ExperimentKind, assignments));
        }

        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(new ClassroomDto(students, lessonDtos, warnings));
    }

    /// <summary>把时长说成「N 分钟」：课堂上看秒没有意义。</summary>
    private static long Minutes(TimeSpan span) => (long)Math.Max(1, Math.Round(span.TotalMinutes));

    /// <summary>批量收尾：教师停止课堂里的实例，回收端口与凭据。</summary>
    private static async Task<IResult> StopAsync(
        HttpContext context,
        RunManager manager,
        AuditService audit,
        ClassroomStopRequest? request,
        CancellationToken cancellationToken)
    {
        string? teacher = CurrentUserResolver.Resolve(context);
        if (teacher is null)
        {
            return Results.Unauthorized();
        }

        if (request is null || request.RunIds.Count == 0)
        {
            return Results.BadRequest("请先选择要停止的实例。");
        }

        if (request.RunIds.Count > 200)
        {
            return Results.BadRequest("一次最多停止 200 个实例。");
        }

        int stopped = 0;
        int already = 0;
        int missing = 0;
        foreach (string runId in request.RunIds.Distinct(StringComparer.Ordinal))
        {
            StopOutcome outcome = await manager.StopByTeacherAsync(runId);
            switch (outcome)
            {
                case StopOutcome.Stopped:
                    stopped++;
                    break;
                case StopOutcome.AlreadyStopped:
                    already++;
                    break;
                default:
                    missing++;
                    break;
            }

            await audit.RecordAsync("run.stop.classroom", teacher, "run", runId,
                $"课堂收尾：{outcome}", context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        }

        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(new ClassroomStopResultDto(stopped, already, missing));
    }
}
