using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Storage;
using SimYard.Host.Contracts;
using SimYard.Host.Simulation;
using SimYard.Scenes;
using SimYard.Storage;

namespace SimYard.Host.Api;

/// <summary>教师发布不可变的课次，学生领取自己的独立环境。发布本身不会启动协议。</summary>
public static class LessonsApi
{
    public static void MapLessonEndpoints(this WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/lessons").RequireAuthorization();
        group.AddEndpointFilter(async (context, next) =>
        {
            try
            {
                return await next(context);
            }
            catch (LessonSnapshotException)
            {
                return Results.Problem(statusCode: StatusCodes.Status409Conflict, detail: "课程快照与发布版本不一致，请联系授课教师。");
            }
        });
        group.MapPost("/", PublishAsync);
        group.MapGet("/", ListAsync);
        group.MapGet("/{id:int}", GetAsync);
        group.MapPost("/{id:int}/claim", ClaimAsync);
    }

    private static async Task<IResult> PublishAsync(
        HttpContext context,
        PublishLessonRequest request,
        SceneTemplateService templates,
        LessonPublicationService lessons,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        if (!HasRole(context, LessonAccess.CanPublish))
        {
            return Results.Forbid();
        }

        string owner = context.User.Identity!.Name!;
        if (string.IsNullOrWhiteSpace(request.Title) || request.StudentUserNames is not { Length: > 0 })
        {
            return Invalid("请填写实验标题和至少一位学生的登录名。");
        }

        if (request.ProbeMap is not (null or "A" or "B")
            || (request.SceneTemplateId.HasValue && request.ProbeMap is not null))
        {
            return Invalid("只有内置首课可以选择 A 或 B 接线方案。");
        }

        try
        {
            SceneTemplate template = request.SceneTemplateId is null
                ? GreenhouseTemplate.CreateTeachingLesson(swapProbeAddresses: request.ProbeMap == "B")
                : await RunsApi.ResolveTemplateAsync(request.SceneTemplateId, templates, owner, cancellationToken);

            // 与实际运行共用构建器；保留完整配置及地址映射，不在领取时重查可变的源模板。
            GreenhouseTemplate.CreateBuilder().Build(template);
            string json = JsonSerializer.Serialize(template, SceneTemplateSerializer.Options);
            await using IDbContextTransaction transaction = await audit.BeginTransactionAsync(cancellationToken);
            LessonPublication lesson = await lessons.PublishAsync(
                owner, request.Title, json, request.StudentUserNames, request.Instructions ?? string.Empty, cancellationToken);
            await audit.RecordAsync("lesson.publish", owner, "lesson", lesson.Id.ToString(),
                $"分配 {request.StudentUserNames.Length} 人，场景 {lesson.SnapshotHash}",
                context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.Created($"/api/lessons/{lesson.Id}", ToDto(lesson, null));
        }
        catch (ArgumentException exception)
        {
            return Invalid(exception.Message);
        }
        catch (JsonException)
        {
            return Invalid("模板文件无效，请检查后再发布。");
        }
        catch (KeyNotFoundException)
        {
            return Results.NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Results.Forbid();
        }
    }

    private static async Task<IResult> ListAsync(
        HttpContext context, LessonPublicationService lessons, RunManager manager, CancellationToken cancellationToken)
    {
        string user = context.User.Identity!.Name!;
        IReadOnlyList<LessonPublicationSummary> visible = await lessons.ListForAsync(user, cancellationToken);
        Dictionary<int, string> active = manager.ListFor(user)
            .Where(run => run.LessonId.HasValue)
            .ToDictionary(run => run.LessonId!.Value, run => run.Id);
        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(visible.Select(lesson => new LessonDto(
            lesson.Id, lesson.Title, lesson.Instructions, lesson.OwnerId, lesson.SnapshotHash,
            lesson.PublishedAt, active.GetValueOrDefault(lesson.Id))));
    }

    private static async Task<IResult> GetAsync(
        int id, HttpContext context, LessonPublicationService lessons, RunManager manager,
        CancellationToken cancellationToken)
    {
        string user = context.User.Identity!.Name!;
        LessonPublication? lesson = await lessons.FindAsync(id, user, cancellationToken);
        if (lesson is null)
        {
            return Results.NotFound();
        }

        string? runId = manager.ListFor(user).FirstOrDefault(run => run.LessonId == id)?.Id;
        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(ToDto(lesson, runId));
    }

    private static async Task<IResult> ClaimAsync(
        int id, HttpContext context, LessonPublicationService lessons, RunManager manager,
        AuditService audit, CancellationToken cancellationToken)
    {
        if (!HasRole(context, LessonAccess.CanClaim))
        {
            return Results.Forbid();
        }

        string student = context.User.Identity!.Name!;
        LessonPublication? lesson = await lessons.FindForClaimAsync(id, student, cancellationToken);
        if (lesson is null)
        {
            return Results.NotFound();
        }

        try
        {
            (RunInstance run, bool reused) = await manager.ClaimAsync(
                lesson, student, audit, context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
            return Results.Ok(new LessonClaimDto(id, run.Id, lesson.SnapshotHash, reused));
        }
        catch (RunConflictException exception)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, detail: exception.Message);
        }
        catch (Exception exception) when (exception is SceneValidationException or JsonException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, detail: "此版本场景无法启动，请联系授课教师。");
        }
    }

    private static bool HasRole(HttpContext context, Func<UserRole, bool> allowed) =>
        Enum.TryParse(context.User.FindFirstValue(ClaimTypes.Role), out UserRole role) && allowed(role);

    private static IResult Invalid(string message) =>
        Results.Problem(statusCode: StatusCodes.Status400BadRequest, detail: message);

    private static LessonDto ToDto(LessonPublication lesson, string? runId) =>
        new(lesson.Id, lesson.Title, lesson.Instructions, lesson.OwnerId, lesson.SnapshotHash, lesson.PublishedAt, runId);
}
