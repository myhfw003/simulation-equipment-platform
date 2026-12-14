using Microsoft.AspNetCore.Http.HttpResults;
using SimYard.Host.Contracts;
using SimYard.Host.Simulation;
using SimYard.Scenes;

namespace SimYard.Host.Api;

/// <summary>
/// 运行实例的 REST 接口。契约见 <c>docs/02-架构设计.md</c> §7.1。
/// </summary>
public static class RunsApi
{
    /// <summary>把运行实例接口挂到应用上。</summary>
    public static void MapRunEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/runs");

        group.MapPost("/", CreateAsync);
        group.MapGet("/", List);
        group.MapGet("/{runId}", Get);
        group.MapGet("/{runId}/connection-info", GetConnectionInfo);
        group.MapPost("/{runId}/stop", Stop);
    }

    private static async Task<IResult> CreateAsync(
        HttpContext context,
        RunManager manager,
        CancellationToken cancellationToken)
    {
        var request = await context.Request.ReadFromJsonAsync<CreateRunRequest>(cancellationToken);
        var owner = CurrentUser(context);

        // 目前只有内置的温室模板；场景模板存储落地后按 SceneTemplateId 查找。
        var template = GreenhouseTemplate.CreateDefault(request?.SceneTemplateId);

        try
        {
            var run = await manager.CreateAsync(owner, request?.Name ?? template.Name, template, cancellationToken);
            return Results.Created($"/api/runs/{run.Id}", ToDetail(run));
        }
        catch (InvalidOperationException exception)
        {
            return Results.Problem(exception.Message, statusCode: StatusCodes.Status409Conflict);
        }
    }

    private static IResult List(HttpContext context, RunManager manager)
    {
        var runs = manager.ListFor(CurrentUser(context)).Select(ToDetail);
        return Results.Ok(runs);
    }

    private static IResult Get(string runId, HttpContext context, RunManager manager)
    {
        var run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        if (!run.OwnerId.Equals(CurrentUser(context), StringComparison.Ordinal))
        {
            // 没有认证方案时 Results.Forbid() 会抛异常，这里直接给 403。
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        return Results.Ok(ToDetail(run));
    }

    private static IResult GetConnectionInfo(string runId, HttpContext context, RunManager manager)
    {
        var run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        if (!run.OwnerId.Equals(CurrentUser(context), StringComparison.Ordinal))
        {
            // 没有认证方案时 Results.Forbid() 会抛异常，这里直接给 403。
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        var info = run.Context.ConnectionInfo;

        return Results.Ok(new ConnectionInfoDto(
            info.Host,
            info.Port,
            info.UnitId,
            info.MqttHost,
            info.MqttPort,
            info.MqttUserName,
            info.MqttPassword,
            info.MqttTopicPrefix));
    }

    private static async Task<IResult> Stop(string runId, HttpContext context, RunManager manager)
    {
        var stopped = await manager.StopAsync(CurrentUser(context), runId);
        return stopped ? Results.NoContent() : Results.NotFound();
    }

    private static RunDetail ToDetail(RunInstance run) => new(
        run.Id,
        run.Name,
        run.State.ToString(),
        run.OwnerId,
        run.CreatedAt,
        run.Engine.Components.Count,
        run.Engine.StepSeconds,
        run.Engine.SimTime);

    /// <summary>
    /// 当前用户。认证切片落地前，用请求头 <c>X-SimYard-User</c> 占位。
    /// </summary>
    /// <remarks>
    /// 之所以敢先用请求头：它只是「身份从哪里来」的可替换实现，
    /// 归属校验的逻辑（谁能看、谁能停）已经是最终形态，接上 Cookie 认证后不用改。
    /// </remarks>
    private static string CurrentUser(HttpContext context) =>
        context.Request.Headers["X-SimYard-User"].FirstOrDefault() is { Length: > 0 } user
            ? user
            : "local";
}
