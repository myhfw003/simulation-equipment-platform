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

    /// <summary>课堂总览：学生名册与各课次下每个学生的状态。</summary>
    private static async Task<IResult> ListAsync(
        HttpContext context,
        LessonPublicationService lessons,
        ExperimentLedger ledger,
        AccountService accounts,
        RunManager manager,
        CancellationToken cancellationToken)
    {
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
                assignments.Add(new ClassroomAssignmentDto(
                    student, claim is not null, claim?.RunId ?? run?.Id, state,
                    claim?.EndedAt, claim?.Interrupted ?? false));
            }

            lessonDtos.Add(new ClassroomLessonDto(
                lesson.Id, lesson.Title, lesson.SnapshotHash, lesson.PublishedAt,
                lesson.ExperimentKind, assignments));
        }

        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(new ClassroomDto(students, lessonDtos));
    }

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
