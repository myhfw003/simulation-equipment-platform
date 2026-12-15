using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore.Storage;
using SimYard.Core;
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
        // 设备类型元数据：界面据此画布与生成参数表单，不在前端硬编码设备清单。
        app.MapGet("/api/component-types", ListDeviceTypes).RequireAuthorization();
        group.MapGet("/{id:int}", Get);
        group.MapPut("/{id:int}", UpdateAsync);
        group.MapDelete("/{id:int}", DeleteAsync)
            .RequireAuthorization(new AuthorizeAttribute { Roles = nameof(UserRole.Admin) });
    }

    /// <summary>列出设备类型元数据：端口、点位与可调参数。</summary>
    private static IResult ListDeviceTypes(HttpContext context, IReadOnlyList<DeviceTypeDescriptor> types)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(types);
    }

    private static async Task<IResult> List(
        HttpContext context,
        SceneTemplateService templates)
    {
        var owner = CurrentUserResolver.Resolve(context);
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
        CancellationToken cancellationToken)
    {
        var owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        if (!IsTeacher(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        var template = await context.Request.ReadFromJsonAsync<SceneTemplate>(cancellationToken);
        if (!TryValidate(template, out string? error))
        {
            return Results.BadRequest(error);
        }

        var json = JsonSerializer.Serialize(template, SceneTemplateSerializer.Options);
        await using IDbContextTransaction transaction = await audit.BeginTransactionAsync(cancellationToken);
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

        await transaction.CommitAsync(cancellationToken);
        return Results.Created($"/api/scene-templates/{record.Id}", ToSummary(record));
    }

    private static async Task<IResult> Get(
        int id,
        HttpContext context,
        SceneTemplateService templates)
    {
        var owner = CurrentUserResolver.Resolve(context);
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
        AuditService audit,
        CancellationToken cancellationToken)
    {
        var owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        if (!IsTeacher(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        var template = await context.Request.ReadFromJsonAsync<SceneTemplate>(cancellationToken);
        if (!TryValidate(template, out string? error))
        {
            return Results.BadRequest(error);
        }

        await using IDbContextTransaction transaction = await audit.BeginTransactionAsync(cancellationToken);
        var record = await templates.FindAsync(id, cancellationToken);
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
            isPublic: record.IsPublic,
            cancellationToken);

        if (updated is null)
        {
            return Results.NotFound();
        }

        await audit.RecordAsync("scene-template.update", owner, "scene-template", id.ToString(),
            updated.Name, SourceIp(context), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Results.Ok(ToSummary(updated));
    }

    private static async Task<IResult> DeleteAsync(
        int id,
        HttpContext context,
        SceneTemplateService templates,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        await using IDbContextTransaction transaction = await audit.BeginTransactionAsync(cancellationToken);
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

        await transaction.CommitAsync(cancellationToken);
        return Results.NoContent();
    }

    // 与启动实例共用构建规则。这里只建内存模型，不申请端口、凭据或启动引擎。
    private static bool TryValidate([NotNullWhen(true)] SceneTemplate? template, out string? error)
    {
        if (template is null || string.IsNullOrWhiteSpace(template.Name) || template.Name.Length > 128)
        {
            error = "模板名称不能为空且不能超过 128 个字符。";
            return false;
        }

        try
        {
            GreenhouseTemplate.CreateBuilder().Build(template);
            error = null;
            return true;
        }
        catch (SceneValidationException exception)
        {
            error = exception.Message;
            return false;
        }
    }

    /// <summary>来源 IP。</summary>
    /// <summary>与认证接口一致：只取宿主解析到的远端地址，不采信转发头。</summary>
    private static string SourceIp(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? string.Empty;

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
