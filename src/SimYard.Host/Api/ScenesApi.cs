using Microsoft.AspNetCore.Authorization;
using SimYard.Host.Contracts;
using SimYard.Host.Scenes;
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

        // 展开成实例：生成设备、接线、排地址、起仿真。
        group.MapPost("/{id:int}/instances", InstantiateAsync).RequireAuthorization();

        var instances = app.MapGroup("/api/scene-instances");
        instances.MapGet("/", ListInstancesAsync).RequireAuthorization();
        instances.MapGet("/{id:int}", GetInstanceAsync).RequireAuthorization();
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

        InstantiateSceneRequest? request = null;
        if (context.Request.ContentLength is > 0)
        {
            request = await context.Request.ReadFromJsonAsync<InstantiateSceneRequest>(cancellationToken);
        }

        try
        {
            SceneInstanceDto instance = await scenes.InstantiateAsync(
                owner, id, request ?? new InstantiateSceneRequest(), cancellationToken);
            await audit.RecordAsync("scene.instantiate", owner, "scene", id.ToString(),
                $"展开场景 {instance.Name}（{instance.Mode}，{instance.Devices.Count} 台设备）",
                SourceIp(context), cancellationToken);
            return Results.Created($"/api/scene-instances/{instance.Id}", instance);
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

    private static string SourceIp(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "-";
}
