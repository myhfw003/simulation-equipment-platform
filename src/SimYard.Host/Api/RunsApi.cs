using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using SimYard.Host.Contracts;
using SimYard.Host.Simulation;
using SimYard.Storage;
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
        group.MapPost("/{runId}/activate", Activate);
        group.MapPost("/{runId}/deactivate", Deactivate);
    }

    private static async Task<IResult> CreateAsync(
        HttpContext context,
        RunManager manager,
        SceneTemplateService templates,
        AuditService audit,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var owner = CurrentUserResolver.Resolve(context, environment);
        if (owner is null)
        {
            await audit.RecordAsync("run.create.denied", null, "run", null, "未登录", SourceIp(context), cancellationToken);
            return Results.Unauthorized();
        }

        var request = await context.Request.ReadFromJsonAsync<CreateRunRequest>(cancellationToken);

        try
        {
            var template = await ResolveTemplateAsync(request?.SceneTemplateId, templates, owner);

            var run = await manager.CreateAsync(owner, request?.Name ?? template.Name, template, cancellationToken);
            await audit.RecordAsync(
                "run.create",
                owner,
                "run",
                run.Id,
                $"端口 {run.Port}",
                SourceIp(context),
                cancellationToken);

            return Results.Created($"/api/runs/{run.Id}", ToDetail(run));
        }
        catch (InvalidOperationException exception)
        {
            return Results.Problem(exception.Message, statusCode: StatusCodes.Status409Conflict);
        }
        catch (KeyNotFoundException exception)
        {
            return Results.NotFound(exception.Message);
        }
        catch (UnauthorizedAccessException)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }
    }

    private static IResult List(HttpContext context, RunManager manager, IHostEnvironment environment)
    {
        var owner = CurrentUserResolver.Resolve(context, environment);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        var runs = manager.ListFor(owner).Select(ToDetail);
        return Results.Ok(runs);
    }

    private static IResult Get(string runId, HttpContext context, RunManager manager, IHostEnvironment environment)
    {
        var owner = CurrentUserResolver.Resolve(context, environment);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        var run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        if (!run.OwnerId.Equals(owner, StringComparison.Ordinal))
        {
            // 没有认证方案时 Results.Forbid() 会抛异常，这里直接给 403。
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        return Results.Ok(ToDetail(run));
    }

    private static IResult GetConnectionInfo(
        string runId,
        HttpContext context,
        RunManager manager,
        IHostEnvironment environment)
    {
        var owner = CurrentUserResolver.Resolve(context, environment);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        var run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        if (!run.OwnerId.Equals(owner, StringComparison.Ordinal))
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

    private static async Task<IResult> Stop(
        string runId,
        HttpContext context,
        RunManager manager,
        AuditService audit,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var owner = CurrentUserResolver.Resolve(context, environment);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        var stopped = await manager.StopAsync(owner, runId);
        if (!stopped)
        {
            await audit.RecordAsync("run.stop.denied", owner, "run", runId, "不是自己的实例", SourceIp(context), cancellationToken);
            return Results.NotFound();
        }

        await audit.RecordAsync("run.stop", owner, "run", runId, null, SourceIp(context), cancellationToken);
        return Results.NoContent();
    }

    /// <summary>取场景模板。未指定时用内置的温室模板。</summary>
    private static async Task<SceneTemplate> ResolveTemplateAsync(
        int? sceneTemplateId,
        SceneTemplateService templates,
        string owner)
    {
        if (sceneTemplateId is null)
        {
            return GreenhouseTemplate.CreateDefault();
        }

        var record = await templates.FindAsync(sceneTemplateId.Value);
        if (record is null)
        {
            throw new KeyNotFoundException($"场景模板 {sceneTemplateId} 不存在");
        }

        if (!record.IsPublic && !record.OwnerId.Equals(owner, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("无权使用该场景模板");
        }

        var template = JsonSerializer.Deserialize<SceneTemplate>(record.Json, SceneTemplateSerializer.Options);
        return template ?? throw new InvalidOperationException($"场景模板 {sceneTemplateId} 已损坏");
    }

    /// <summary>激活 Modbus 连接：开始监听，并只接受来自调用方 IP 的连接。</summary>
    private static async Task<IResult> Activate(
        string runId,
        HttpContext context,
        RunManager manager,
        AuditService audit,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var owner = CurrentUserResolver.Resolve(context, environment);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        var run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        if (!run.OwnerId.Equals(owner, StringComparison.Ordinal))
        {
            await audit.RecordAsync("run.activate.denied", owner, "run", runId, null, SourceIp(context), cancellationToken);
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        await run.ActivateAsync(SourceIp(context));
        await audit.RecordAsync(
            "run.activate",
            owner,
            "run",
            runId,
            $"绑定 IP {SourceIp(context)}",
            SourceIp(context),
            cancellationToken);

        return Results.Ok(new ConnectionActivationDto(
            run.Id,
            run.Port,
            run.IsActivated,
            run.AllowedIp));
    }

    /// <summary>撤销激活：停止监听。</summary>
    private static async Task<IResult> Deactivate(
        string runId,
        HttpContext context,
        RunManager manager,
        AuditService audit,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var owner = CurrentUserResolver.Resolve(context, environment);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        var run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        if (!run.OwnerId.Equals(owner, StringComparison.Ordinal))
        {
            await audit.RecordAsync("run.deactivate.denied", owner, "run", runId, null, SourceIp(context), cancellationToken);
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        await run.DeactivateAsync();
        await audit.RecordAsync("run.deactivate", owner, "run", runId, null, SourceIp(context), cancellationToken);

        return Results.Ok(new ConnectionActivationDto(
            run.Id,
            run.Port,
            run.IsActivated,
            run.AllowedIp));
    }

    /// <summary>
    /// 调用方的来源 IP。反向代理后面要用 X-Forwarded-For，
    /// 取不到时按本机处理——总比不激活强。
    /// </summary>
    private static string SourceIp(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString()
        ?? context.Request.Headers["X-Forwarded-For"].FirstOrDefault()?.Split(',')[0].Trim()
        ?? "127.0.0.1";

    private static RunDetail ToDetail(RunInstance run) => new(
        run.Id,
        run.Name,
        run.State.ToString(),
        run.OwnerId,
        run.CreatedAt,
        run.Engine.Components.Count,
        run.Engine.StepSeconds,
        run.Engine.SimTime,
        run.IsActivated,
        run.AllowedIp);

}
