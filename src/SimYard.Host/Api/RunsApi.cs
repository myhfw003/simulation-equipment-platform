using System.Text.Json;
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
        group.MapGet("/{runId}/wiring", GetWiring);
        group.MapPost("/{runId}/stop", Stop);
        group.MapPost("/{runId}/activate", Activate);
        group.MapPost("/{runId}/deactivate", Deactivate);
    }

    private static async Task<IResult> CreateAsync(
        HttpContext context,
        RunManager manager,
        SceneTemplateService templates,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        var owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            await audit.RecordAsync("run.create.denied", null, "run", null, "未登录", SourceIp(context), cancellationToken);
            return Results.Unauthorized();
        }

        var request = await context.Request.ReadFromJsonAsync<CreateRunRequest>(cancellationToken);

        try
        {
            var template = await ResolveTemplateAsync(request?.SceneTemplateId, templates, owner, cancellationToken);

            var run = await manager.CreateAsync(owner, request?.Name ?? template.Name, template, cancellationToken);
            try
            {
                await audit.RecordAsync(
                    "run.create",
                    owner,
                    "run",
                    run.Id,
                    $"端口 {run.Port}",
                    SourceIp(context),
                    cancellationToken);
            }
            catch
            {
                // 审计是创建的一部分。写入失败或请求提前取消时补偿内存中的实例。
                await run.StopAsync();
                throw;
            }

            return Results.Created($"/api/runs/{run.Id}", ToDetail(run));
        }
        catch (SceneValidationException exception)
        {
            return Results.BadRequest(exception.Message);
        }
        catch (JsonException)
        {
            return Results.BadRequest("场景模板格式无效。");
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

    private static IResult List(HttpContext context, RunManager manager)
    {
        var owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        // 学生只看自己的实例；教师与管理员巡视全部实例，可用 owner 参数按归属筛选。
        bool mayViewAll = CurrentUserResolver.Role(context) is { } role && LessonAccess.CanViewAllInstances(role);
        IReadOnlyList<RunInstance> runs = mayViewAll ? manager.ListAll() : manager.ListFor(owner);
        if (mayViewAll)
        {
            string? ownerFilter = context.Request.Query["owner"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(ownerFilter))
            {
                runs = runs.Where(run => run.OwnerId.Equals(ownerFilter, StringComparison.Ordinal)).ToList();
            }
        }

        return Results.Ok(runs.Select(ToDetail));
    }

    private static IResult Get(string runId, HttpContext context, RunManager manager)
    {
        var owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        var run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        // 教师与管理员可查看他人实例的状态，用于巡视与排障；凭据与接线单仍只给归属者。
        bool mayViewAll = CurrentUserResolver.Role(context) is { } role && LessonAccess.CanViewAllInstances(role);
        if (!run.OwnerId.Equals(owner, StringComparison.Ordinal) && !mayViewAll)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        return Results.Ok(ToDetail(run));
    }

    private static IResult GetConnectionInfo(
        string runId,
        HttpContext context,
        RunManager manager)
    {
        var owner = CurrentUserResolver.Resolve(context);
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
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        context.Response.Headers.CacheControl = "private, no-store";
        var info = run.Context.ConnectionInfo;

        return Results.Ok(new ConnectionInfoDto(
            manager.ModbusPublicHost,
            info.Port,
            info.UnitId,
            manager.MqttPublicHost,
            info.MqttPort,
            info.MqttUserName,
            info.MqttPassword,
            info.MqttTopicPrefix));
    }

    private static IResult GetWiring(string runId, string? format, HttpContext context, RunManager manager)
    {
        string? user = CurrentUserResolver.Resolve(context);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        RunInstance? run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        if (!LessonAccess.CanReadWiring(user, run.OwnerId))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        context.Response.Headers.CacheControl = "private, no-store";
        WiringSheet sheet = WiringSheet.From(run.Context, run.LessonId, run.SnapshotHash);
        return format?.ToLowerInvariant() switch
        {
            null or "json" => Results.Ok(sheet),
            "csv" => Results.File(sheet.ToCsv(), "text/csv; charset=utf-8", $"wiring-{run.Id}.csv"),
            _ => Results.Problem(detail: "点表格式仅支持 json 或 csv。", statusCode: StatusCodes.Status400BadRequest),
        };
    }

    private static async Task<IResult> Stop(
        string runId,
        HttpContext context,
        RunManager manager,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        var owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        RunInstance? instance = manager.Find(runId);
        var stopped = await manager.StopAsync(owner, runId);
        if (!stopped)
        {
            await audit.RecordAsync("run.stop.denied", owner, "run", runId, "不是自己的实例", SourceIp(context), cancellationToken);
            return Results.NotFound();
        }

        if (instance?.EvidenceWriteFailed == true)
        {
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                detail: "实例已停止，但实验记录未能完整保存，请联系授课教师。");
        }

        await audit.RecordAsync("run.stop", owner, "run", runId, null, SourceIp(context), cancellationToken);
        return Results.NoContent();
    }

    /// <summary>取场景模板。未指定时用内置的温室模板。</summary>
    internal static async Task<SceneTemplate> ResolveTemplateAsync(
        int? sceneTemplateId,
        SceneTemplateService templates,
        string owner,
        CancellationToken cancellationToken)
    {
        if (sceneTemplateId is null)
        {
            return GreenhouseTemplate.CreateDefault();
        }

        var record = await templates.FindAsync(sceneTemplateId.Value, cancellationToken);
        if (record is null)
        {
            throw new KeyNotFoundException($"场景模板 {sceneTemplateId} 不存在");
        }

        if (!LessonAccess.CanUseTemplate(owner, record))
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
        CancellationToken cancellationToken)
    {
        var owner = CurrentUserResolver.Resolve(context);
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

        try
        {
            if (!await run.ActivateAsync(SourceIp(context)))
            {
                return Results.NotFound();
            }
        }
        catch (InvalidOperationException exception)
        {
            return Results.Problem(exception.Message, statusCode: StatusCodes.Status409Conflict);
        }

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
        CancellationToken cancellationToken)
    {
        var owner = CurrentUserResolver.Resolve(context);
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

        if (await run.DeactivateAsync())
        {
            await audit.RecordAsync("run.deactivate", owner, "run", runId, null, SourceIp(context), cancellationToken);
        }

        return Results.Ok(new ConnectionActivationDto(
            run.Id,
            run.Port,
            run.IsActivated,
            run.AllowedIp));
    }

    // 只使用宿主解析的远端地址，不直接采信客户端提供的转发头。
    private static string SourceIp(HttpContext context)
    {
        System.Net.IPAddress? address = context.Connection.RemoteIpAddress;
        return address?.IsIPv4MappedToIPv6 == true ? address.MapToIPv4().ToString() : address?.ToString() ?? "127.0.0.1";
    }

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
