using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using SimYard.Core;
using SimYard.Host.Contracts;
using SimYard.Host.Devices;
using SimYard.Host.Scenes;
using SimYard.Host.Simulation;
using SimYard.Storage;

namespace SimYard.Host.Api;

/// <summary>
/// 场景接口。场景是过程底座加若干种设备，各有不同数量；展开成实例后即可连接。
/// </summary>
public static class ScenesApi
{
    /// <summary>把场景接口挂到应用上。</summary>
    public static void MapSceneEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/scenes");

        group.MapGet("/", ListAsync).RequireAuthorization();
        group.MapGet("/process-types", ListProcessTypes).RequireAuthorization();
        group.MapGet("/{id:int}", GetAsync).RequireAuthorization();
        group.MapPost("/", SaveAsync).RequireAuthorization();
        group.MapPut("/{id:int}", SaveAsync).RequireAuthorization();
        group.MapDelete("/{id:int}", DeleteAsync).RequireAuthorization();
        // 备份导出：全部场景（含私有）的模板，管理员可调。
        group.MapGet("/export", ExportAsync).RequireAuthorization();

        // 展开成实例：生成设备、接线、排地址、起仿真。
        group.MapPost("/{id:int}/instances", InstantiateAsync).RequireAuthorization();

        // 过程底座的参数元数据。表单照它生成，不在前端硬编码一份参数表。
        var processTypes = app.MapGroup("/api/process-types");
        processTypes.MapGet("/{type}", GetProcessType).RequireAuthorization();

        var instances = app.MapGroup("/api/scene-instances");
        instances.MapGet("/", ListInstancesAsync).RequireAuthorization();
        instances.MapGet("/{id:int}", GetInstanceAsync).RequireAuthorization();

        // 共享实例：创建者发邀请码，别人凭码加入。参与者与创建者同权。
        instances.MapPost("/{id:int}/invite", InviteAsync).RequireAuthorization();
        instances.MapPost("/{id:int}/join", JoinAsync).RequireAuthorization();
        // 只凭邀请码加入：用户不必先知道实例号。
        instances.MapPost("/join", JoinByCodeAsync).RequireAuthorization();
        instances.MapGet("/{id:int}/participants", ListParticipantsAsync).RequireAuthorization();
    }

    /// <summary>
    /// 一个过程底座的参数元数据：参数名、显示名、单位、默认值、范围与说明。
    /// </summary>
    /// <remarks>
    /// 元数据由实际构建的组件推导，不是另写一份描述。
    /// 前端照这份清单生成参数表单，设备改了参数，界面自动跟着变。
    /// </remarks>
    private static IResult GetProcessType(string type, HttpContext context)
    {
        if (CurrentUserResolver.Resolve(context) is null)
        {
            return Results.Unauthorized();
        }

        if (!SceneService.ProcessTypes.Contains(type, StringComparer.OrdinalIgnoreCase))
        {
            return Results.NotFound($"没有这个过程底座：{type}。");
        }

        DeviceTypeDescriptor? descriptor = DeviceLibraryService.FindType(type);
        if (descriptor is null)
        {
            return Results.NotFound($"没有这个过程底座：{type}。");
        }

        return Results.Ok(new ProcessTypeDto(
            descriptor.Type,
            descriptor.DisplayName,
            descriptor.Category,
            descriptor.Parameters
                .Select(parameter => new ProcessParameterDto(
                    parameter.Name,
                    parameter.DisplayName,
                    parameter.Kind,
                    parameter.Unit,
                    parameter.DefaultNumber,
                    parameter.DefaultText,
                    parameter.Min,
                    parameter.Max,
                    parameter.Options,
                    parameter.Description))
                .ToList()));
    }

    /// <summary>可用的过程底座。</summary>
    private static IResult ListProcessTypes(HttpContext context)
    {
        if (CurrentUserResolver.Resolve(context) is null)
        {
            return Results.Unauthorized();
        }

        return Results.Ok(SceneService.ProcessTypes);
    }

    private static async Task<IResult> ListAsync(
        HttpContext context,
        SceneService scenes,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        return Results.Ok(await scenes.ListAsync(owner, cancellationToken));
    }

    private static async Task<IResult> GetAsync(
        int id,
        HttpContext context,
        SceneService scenes,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        try
        {
            return Results.Ok(await scenes.GetAsync(id, owner, cancellationToken));
        }
        catch (SceneNotFoundException error)
        {
            return Results.NotFound(error.Message);
        }
    }

    private static async Task<IResult> SaveAsync(
        int? id,
        HttpContext context,
        SceneService scenes,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        SceneSaveRequest? request = await context.Request.ReadFromJsonAsync<SceneSaveRequest>(cancellationToken);
        if (request is null)
        {
            return Results.BadRequest("请提供场景内容。");
        }

        try
        {
            SceneDto scene = await scenes.SaveAsync(owner, id, request, cancellationToken);
            await audit.RecordAsync("scene.save", owner, "scene", scene.Id.ToString(),
                $"{(id is null ? "新建" : "修改")}场景 {scene.Name}", SourceIp(context), cancellationToken);
            return id is null ? Results.Created($"/api/scenes/{scene.Id}", scene) : Results.Ok(scene);
        }
        catch (SceneNotFoundException error)
        {
            return Results.NotFound(error.Message);
        }
        catch (SceneException error)
        {
            return Results.BadRequest(error.Message);
        }
    }

    /// <summary>
    /// 备份导出：全部场景（含私有）的模板，管理员可调。不含运行实例、账号与凭据。
    /// </summary>
    private static async Task<IResult> ExportAsync(
        HttpContext context,
        SceneService scenes,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? user = CurrentUserResolver.Resolve(context);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        if (CurrentUserResolver.Role(context) != UserRole.Admin)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        SceneExport export = await scenes.ExportAsync(cancellationToken);
        await audit.RecordAsync("scene.export", user, "scene", "all", $"导出 {export.Scenes.Count} 个场景",
            SourceIp(context), cancellationToken);
        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(export);
    }

    private static async Task<IResult> DeleteAsync(
        int id,
        HttpContext context,
        SceneService scenes,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        try
        {
            bool removed = await scenes.DeleteAsync(id, owner, cancellationToken);
            if (!removed)
            {
                return Results.NotFound();
            }

            await audit.RecordAsync("scene.delete", owner, "scene", id.ToString(),
                "删除场景", SourceIp(context), cancellationToken);
            return Results.NoContent();
        }
        catch (SceneNotFoundException error)
        {
            return Results.NotFound(error.Message);
        }
    }

    private static async Task<IResult> InstantiateAsync(
        int id,
        HttpContext context,
        SceneService scenes,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        // 请求体可能没有，也可能是分块传输（此时 ContentLength 为 null）。
        // 所以直接尝试读，读不出来就用默认值。
        InstantiateSceneRequest? request = null;
        try
        {
            request = await context.Request.ReadFromJsonAsync<InstantiateSceneRequest>(cancellationToken);
        }
        catch (JsonException)
        {
            request = null;
        }

        InstantiateSceneRequest instantiate = request ?? new InstantiateSceneRequest();
        try
        {
            if (instantiate.Count > 1)
            {
                IReadOnlyList<SceneInstanceDto> many = await scenes.InstantiateManyAsync(owner, id, instantiate, cancellationToken);
                await audit.RecordAsync("scene.instantiate", owner, "scene", id.ToString(),
                    $"批量展开场景 {many.Count} 个实例（{many[0].Name} 等）",
                    SourceIp(context), cancellationToken);
                return Results.Created("/api/scene-instances", many);
            }

            SceneInstanceDto instance = await scenes.InstantiateAsync(owner, id, instantiate, cancellationToken);
            await audit.RecordAsync("scene.instantiate", owner, "scene", id.ToString(),
                $"展开场景 {instance.Name}（{instance.Mode}，{instance.Devices.Count} 台设备）",
                SourceIp(context), cancellationToken);
            return Results.Created($"/api/scene-instances/{instance.Id}", instance);
        }
        catch (SceneNotFoundException error)
        {
            return Results.NotFound(error.Message);
        }
        catch (RunConflictException error)
        {
            // 配额与端口池用完：这台机器现在开不了新实例，不该当成场景内容有问题。
            return Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                detail: error.Message);
        }
        catch (SceneException error)
        {
            return Results.BadRequest(error.Message);
        }
    }

    private static async Task<IResult> ListInstancesAsync(
        HttpContext context,
        SceneService scenes,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        return Results.Ok(await scenes.ListInstancesAsync(owner, cancellationToken));
    }

    private static async Task<IResult> GetInstanceAsync(
        int id,
        HttpContext context,
        SceneService scenes,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        try
        {
            return Results.Ok(await scenes.GetInstanceAsync(id, owner, cancellationToken));
        }
        catch (SceneNotFoundException error)
        {
            return Results.NotFound(error.Message);
        }
    }

    /// <summary>生成共享实例的邀请码。只有创建者能发。</summary>
    private static async Task<IResult> InviteAsync(
        int id,
        HttpContext context,
        SceneService scenes,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        try
        {
            SceneInviteDto invite = await scenes.InviteAsync(owner, id, cancellationToken);
            await audit.RecordAsync("scene.invite", owner, "scene-instance", id.ToString(),
                "生成共享实例邀请码", SourceIp(context), cancellationToken);
            return Results.Ok(invite);
        }
        catch (SceneNotFoundException error)
        {
            return Results.NotFound(error.Message);
        }
        catch (SceneException error)
        {
            return Results.BadRequest(error.Message);
        }
    }

    /// <summary>凭邀请码加入共享实例。</summary>
    private static async Task<IResult> JoinAsync(
        int id,
        HttpContext context,
        SceneService scenes,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? user = CurrentUserResolver.Resolve(context);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        SceneJoinRequest? request = await context.Request.ReadFromJsonAsync<SceneJoinRequest>(cancellationToken);
        if (request is null || string.IsNullOrWhiteSpace(request.Code))
        {
            return Results.BadRequest("请填写邀请码。");
        }

        try
        {
            SceneInstanceDto instance = await scenes.JoinAsync(user, id, request.Code, cancellationToken);
            await audit.RecordAsync("scene.join", user, "scene-instance", id.ToString(),
                "加入共享实例", SourceIp(context), cancellationToken);
            return Results.Ok(instance);
        }
        catch (SceneNotFoundException error)
        {
            return Results.NotFound(error.Message);
        }
        catch (SceneException error)
        {
            return Results.BadRequest(error.Message);
        }
    }

    /// <summary>凭邀请码加入共享实例，不用先知道实例号。</summary>
    private static async Task<IResult> JoinByCodeAsync(
        HttpContext context,
        SceneService scenes,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? user = CurrentUserResolver.Resolve(context);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        SceneJoinRequest? request = await context.Request.ReadFromJsonAsync<SceneJoinRequest>(cancellationToken);
        if (request is null || string.IsNullOrWhiteSpace(request.Code))
        {
            return Results.BadRequest("请填写邀请码。");
        }

        try
        {
            SceneInstanceDto instance = await scenes.JoinByCodeAsync(user, request.Code, cancellationToken);
            await audit.RecordAsync("scene.join", user, "scene-instance", instance.Id.ToString(),
                "凭邀请码加入共享实例", SourceIp(context), cancellationToken);
            return Results.Ok(instance);
        }
        catch (SceneException error)
        {
            return Results.BadRequest(error.Message);
        }
    }

    /// <summary>列出共享实例的参与者。</summary>
    private static async Task<IResult> ListParticipantsAsync(
        int id,
        HttpContext context,
        SceneService scenes,
        CancellationToken cancellationToken)
    {
        string? user = CurrentUserResolver.Resolve(context);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        try
        {
            return Results.Ok(await scenes.ListParticipantsAsync(id, user, cancellationToken));
        }
        catch (SceneNotFoundException error)
        {
            return Results.NotFound(error.Message);
        }
    }

    private static string SourceIp(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "-";
}
