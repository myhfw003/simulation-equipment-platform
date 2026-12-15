using System.Security.Claims;
using SimYard.Host.Contracts;
using SimYard.Host.Simulation;
using SimYard.Storage;

namespace SimYard.Host.Api;

/// <summary>复核使用课次的发布归属和领取名单；不授予教师访问学生运行接口的权限。</summary>
public static class ExperimentApi
{
    public static void MapExperimentEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api").RequireAuthorization();
        group.AddEndpointFilter(LessonsApi.HandleLessonErrorAsync);
        group.MapGet("/lessons/{lessonId:int}/experiment", ListAsync);
        group.MapGet("/lessons/{lessonId:int}/experiment/attempts/{runId}", GetAsync);
        group.MapPost("/runs/{runId}/experiment/observations", ReportAsync);
    }

    private static async Task<IResult> ListAsync(
        int lessonId, HttpContext context, LessonPublicationService lessons,
        ExperimentLedger ledger, CancellationToken cancellationToken)
    {
        string viewer = context.User.Identity!.Name!;
        LessonPublication? lesson = await lessons.FindAsync(lessonId, viewer, cancellationToken);
        if (lesson?.ExperimentKind is null)
        {
            return Results.NotFound();
        }

        IReadOnlyList<ExperimentAttempt> attempts = await ledger.ListAsync(lessonId, viewer, cancellationToken);
        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(new { lessonId, lesson.ExperimentKind, attempts });
    }

    private static async Task<IResult> GetAsync(
        int lessonId, string runId, HttpContext context, LessonPublicationService lessons,
        ExperimentLedger ledger, RunManager manager, CancellationToken cancellationToken)
    {
        string viewer = context.User.Identity!.Name!;
        LessonPublication? lesson = await lessons.FindAsync(lessonId, viewer, cancellationToken);
        if (lesson?.ExperimentKind is null || !TryRole(context, out UserRole role))
        {
            return Results.NotFound();
        }

        ExperimentDetails? detail = await ledger.ReadAsync(lessonId, runId, viewer, cancellationToken);
        bool reviewing = LessonAccess.CanReviewExperiment(role, viewer, lesson.OwnerId);
        // 学生名单和旧尝试按账号主键关联；当时的用户名只是显示快照，不作授权依据。
        if (detail is null || (!reviewing && !LessonAccess.CanClaim(role)))
        {
            return Results.NotFound();
        }

        // 结束后不从墙钟反推实验时长；同一个学生重领也不得借用新实例的时钟。
        RunInstance? run = detail.EndedAt is null ? manager.Find(runId) : null;
        double? elapsedSeconds = run?.LessonId == lessonId && run.SnapshotHash == lesson.SnapshotHash
            ? run.ExperimentSeconds : null;
        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(new
        {
            detail.RunId, detail.StudentUserName, detail.StartedAt, detail.EndedAt, detail.ObservationCount,
            detail.Interrupted, elapsedSeconds, detail.Observations,
            events = reviewing ? detail.Events : [],
        });
    }

    private static async Task<IResult> ReportAsync(
        string runId, ObservationRequest request, HttpContext context, RunManager manager,
        ExperimentLedger ledger, CancellationToken cancellationToken)
    {
        string viewer = context.User.Identity!.Name!;
        RunInstance? run = manager.Find(runId);
        if (run?.Experiment is not { } profile || !TryRole(context, out UserRole role)
            || !LessonAccess.CanReportObservation(role, viewer, run.OwnerId))
        {
            return Results.NotFound();
        }

        if (!profile.Accepts(run.Context.Tags, request.Kind, request.TagId))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, detail: "请选择实验支持的观察类型和当前接线单中的有效点位。");
        }

        ExperimentSignal observation = await run.ReportAsync(ledger, request.Kind, request.TagId, cancellationToken);
        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(observation);
    }

    private static bool TryRole(HttpContext context, out UserRole role) =>
        Enum.TryParse(context.User.FindFirstValue(ClaimTypes.Role), out role);
}
