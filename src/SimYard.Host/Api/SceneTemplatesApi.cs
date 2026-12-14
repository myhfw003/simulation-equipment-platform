using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using SimYard.Host.Contracts;
using SimYard.Scenes;
using SimYard.Storage;

namespace SimYard.Host.Api;

/// <summary>
/// 场景模板接口。教师在这里配置场景，学生创建实例时选用。
/// </summary>
public static class SceneTemplatesApi
{
    /// <summary>把场景模板接口挂到应用上。</summary>
    public static void MapSceneTemplateEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/scene-templates");

        group.MapGet("/", List);
        group.MapPost("/", CreateAsync);
        group.MapGet("/{id:int}", Get);
        group.MapPut("/{id:int}", UpdateAsync);
        group.MapDelete("/{id:int}", DeleteAsync)
            .RequireAuthorization(new AuthorizeAttribute { Roles = nameof(UserRole.Admin) });
    }

    private static async Task<IResult> List(
        HttpContext context,
        SceneTemplateService templates,
        IHostEnvironment environment)
    {
        var owner = CurrentUserResolver.Resolve(context, environment);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        var all = await templates.ListAsync();

        // 学生只看得见公开模板与自己创建的模板。
        var visible = all
            .Where(template => template.IsPublic || template.OwnerId == owner)
            .Select(ToSummary)
            .ToList();

        return Results.Ok(visible);
    }

    private static async Task<IResult> CreateAsync(
        HttpContext context,
        SceneTemplateService templates,
        AuditService audit,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var owner = CurrentUserResolver.Resolve(context, environment);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        if (!IsTeacher(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        var template = await context.Request.ReadFromJsonAsync<SceneTemplate>(cancellationToken);
        if (template is null || string.IsNullOrWhiteSpace(template.Name))
        {
            return Results.BadRequest("模板必须有名称");
        }

        var json = JsonSerializer.Serialize(template, SceneTemplateSerializer.Options);
        var record = await templates.CreateAsync(
            template.Name,
            template.SchemaVersion,
            json,
            owner,
            isPublic: true,
            cancellationToken);

        await audit.RecordAsync(
            "scene-template.create",
            owner,
            "scene-template",
            record.Id.ToString(),
            template.Name,
            SourceIp(context),
            cancellationToken);

        return Results.Created($"/api/scene-templates/{record.Id}", ToSummary(record));
    }

    private static async Task<IResult> Get(
        int id,
        HttpContext context,
        SceneTemplateService templates,
        IHostEnvironment environment)
    {
        var owner = CurrentUserResolver.Resolve(context, environment);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        var record = await templates.FindAsync(id);
        if (record is null)
        {
            return Results.NotFound();
        }

        if (!record.IsPublic && !record.OwnerId.Equals(owner, StringComparison.Ordinal) && !IsTeacher(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        var template = JsonSerializer.Deserialize<SceneTemplate>(record.Json, SceneTemplateSerializer.Options);
        return template is null ? Results.NotFound() : Results.Ok(template);
    }

    private static async Task<IResult> UpdateAsync(
        int id,
        HttpContext context,
        SceneTemplateService templates,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var owner = CurrentUserResolver.Resolve(context, environment);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        if (!IsTeacher(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        var template = await context.Request.ReadFromJsonAsync<SceneTemplate>(cancellationToken);
        if (template is null || string.IsNullOrWhiteSpace(template.Name))
        {
            return Results.BadRequest("模板必须有名称");
        }

        var record = await templates.FindAsync(id);
        if (record is null)
        {
            return Results.NotFound();
        }

        if (!record.OwnerId.Equals(owner, StringComparison.Ordinal) && !IsAdmin(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        var json = JsonSerializer.Serialize(template, SceneTemplateSerializer.Options);
        var updated = await templates.UpdateAsync(
            id,
            template.Name,
            template.SchemaVersion,
            json,
            isPublic: true,
            cancellationToken);

        return Results.Ok(ToSummary(updated!));
    }

    private static async Task<IResult> DeleteAsync(
        int id,
        HttpContext context,
        SceneTemplateService templates,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        var deleted = await templates.DeleteAsync(id, cancellationToken);
        if (!deleted)
        {
            return Results.NotFound();
        }

        await audit.RecordAsync(
            "scene-template.delete",
            context.User.Identity?.Name,
            "scene-template",
            id.ToString(),
            null,
            SourceIp(context),
            cancellationToken);

        return Results.NoContent();
    }

    /// <summary>来源 IP。</summary>
    private static string SourceIp(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString()
        ?? context.Request.Headers["X-Forwarded-For"].FirstOrDefault()?.Split(',')[0].Trim()
        ?? string.Empty;

    private static bool IsTeacher(HttpContext context) =>
        context.User.IsInRole(nameof(UserRole.Admin)) || context.User.IsInRole(nameof(UserRole.Teacher));

    private static bool IsAdmin(HttpContext context) => context.User.IsInRole(nameof(UserRole.Admin));

    private static SceneTemplateSummary ToSummary(SceneTemplateRecord record) => new(
        record.Id,
        record.Name,
        record.SchemaVersion,
        record.OwnerId,
        record.IsPublic,
        record.UpdatedAt);
}
