using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore.Storage;
using SimYard.Core;
using SimYard.Host.Contracts;
using SimYard.Host.Devices;
using SimYard.Storage;

namespace SimYard.Host.Api;

/// <summary>
/// 设备库接口。教师在这里批量造设备、指派给学生；学生看到的是分配给自己的那部分。
/// </summary>
/// <remarks>
/// 契约见 <c>docs/13-设备资源模型与授权设计.md</c> §8。
/// </remarks>
public static class DevicesApi
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>把设备库接口挂到应用上。</summary>
    public static void MapDeviceEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/devices");

        group.MapGet("/", ListAsync);
        // 设备类型目录：端口、点位、参数、校准入口与接线端子。场景与设备库据此渲染。
        group.MapGet("/types", ListDeviceTypes);
        group.MapPost("/", CreateOneAsync);
        group.MapPost("/batch", CreateBatchAsync);
        group.MapPost("/{id:int}/clone", CloneAsync);
        group.MapDelete("/{id:int}", RetireAsync);

        // 指派与取消指派。指派决定了谁能在自己的运行实例里拿到这几台设备。
        group.MapPost("/assign", AssignAsync);
        group.MapDelete("/assign", UnassignAsync);
        group.MapGet("/assignments", ListAssignmentsAsync);

        // 批量铺开：把一批设备按学生名单一次分完。
        group.MapPost("/distribute", DistributeAsync);
        group.MapGet("/students", ListStudentsAsync);

        // 共享池：教师点名哪些设备对所有学生开放（只读）。
        group.MapPost("/pool", AddToPoolAsync);
        group.MapDelete("/pool", RemoveFromPoolAsync);
        group.MapGet("/pool", ListPoolAsync);

        // 学生视角：我的设备与点表。
        app.MapGet("/api/my/devices", ListMyDevicesAsync).RequireAuthorization();

        var recipes = app.MapGroup("/api/device-recipes");
        recipes.MapGet("/", ListRecipesAsync);
        recipes.MapPost("/", SaveRecipeAsync);
        recipes.MapPut("/{id:int}", SaveRecipeAsync);
        recipes.MapDelete("/{id:int}", DeleteRecipeAsync);
    }

    /// <summary>列出设备类型元数据：端口、点位与可调参数。</summary>
    private static IResult ListDeviceTypes(
        HttpContext context,
        IReadOnlyList<DeviceTypeDescriptor> types)
    {
        if (CurrentUserResolver.Resolve(context) is null)
        {
            return Results.Unauthorized();
        }

        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(types);
    }

    /// <summary>列出设备实例。</summary>
    private static async Task<IResult> ListAsync(
        HttpContext context,
        DeviceRepository repository,
        CancellationToken cancellationToken)
    {
        if (CurrentUserResolver.Resolve(context) is null)
        {
            return Results.Unauthorized();
        }

        string? type = context.Request.Query["type"];
        string? state = context.Request.Query["state"];
        int skip = ParseInt(context.Request.Query["skip"], 0);
        int take = ParseInt(context.Request.Query["take"], 100);

        IReadOnlyList<DeviceInstanceRow> items = await repository.ListAsync(type, state, skip, take, cancellationToken);
        int total = await repository.CountAsync(type, state, cancellationToken);
        return Results.Ok(new { items = items.Select(ToSummary).ToList(), total });
    }

    /// <summary>新建一台设备。</summary>
    private static async Task<IResult> CreateOneAsync(
        HttpContext context,
        DeviceLibraryService library,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        if (!IsTeacher(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        DeviceBatchRequest? request = await context.Request.ReadFromJsonAsync<DeviceBatchRequest>(cancellationToken);
        if (request is null || request.Items.Count != 1)
        {
            return Results.BadRequest("请提供且只提供一项设备类型。");
        }

        return await ExpandAsync(context, library, audit, owner, request.Items, cancellationToken);
    }

    /// <summary>按「类型 × 数量」批量创建设备。</summary>
    private static async Task<IResult> CreateBatchAsync(
        HttpContext context,
        DeviceLibraryService library,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        if (!IsTeacher(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        DeviceBatchRequest? request = await context.Request.ReadFromJsonAsync<DeviceBatchRequest>(cancellationToken);
        if (request is null)
        {
            return Results.BadRequest("请求体不能为空。");
        }

        return await ExpandAsync(context, library, audit, owner, request.Items, cancellationToken);
    }

    /// <summary>克隆一台设备：换序列号、换校准偏差、换噪声种子。</summary>
    private static async Task<IResult> CloneAsync(
        int id,
        HttpContext context,
        DeviceLibraryService library,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        if (!IsTeacher(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        try
        {
            DeviceInstanceRow created = await library.CloneAsync(id, owner, cancellationToken);
            await audit.RecordAsync("device.clone", owner, "device", created.Id.ToString(),
                created.SerialNumber, SourceIp(context), cancellationToken);
            return Results.Created($"/api/devices/{created.Id}", ToSummary(created));
        }
        catch (DeviceLibraryException exception)
        {
            return Results.BadRequest(exception.Message);
        }
    }

    /// <summary>退役设备。软删除：已派发的副本仍引用着它。</summary>
    private static async Task<IResult> RetireAsync(
        int id,
        HttpContext context,
        DeviceRepository repository,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        if (!IsTeacher(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        bool retired = await repository.RetireAsync(id, owner, cancellationToken);
        if (!retired)
        {
            return Results.NotFound();
        }

        await audit.RecordAsync("device.retire", owner, "device", id.ToString(), null,
            SourceIp(context), cancellationToken);
        return Results.NoContent();
    }

    /// <summary>把设备指派给某个学生。</summary>
    private static async Task<IResult> AssignAsync(
        HttpContext context,
        DeviceAssignmentRepository assignments,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        if (!IsTeacher(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        DeviceAssignRequest? request = await context.Request.ReadFromJsonAsync<DeviceAssignRequest>(cancellationToken);
        if (request is null || string.IsNullOrWhiteSpace(request.AssigneeUserName) || request.InstanceIds.Count == 0)
        {
            return Results.BadRequest("请提供学生登录名与至少一台设备。");
        }

        int count = await assignments.AssignAsync(request.InstanceIds, request.AssigneeUserName, cancellationToken);
        await audit.RecordAsync("device.assign", owner, "device", null,
            $"指派 {count} 台设备给 {request.AssigneeUserName}", SourceIp(context), cancellationToken);
        return Results.Ok(new { assigned = count });
    }

    /// <summary>按学生名单把一批设备铺开。</summary>
    private static async Task<IResult> DistributeAsync(
        HttpContext context,
        DeviceDistributionService distribution,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        if (!IsTeacher(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        DeviceDistributeRequest? request =
            await context.Request.ReadFromJsonAsync<DeviceDistributeRequest>(cancellationToken);
        if (request is null)
        {
            return Results.BadRequest("请提供设备与学生名单。");
        }

        DeviceDistributeResultDto result;
        try
        {
            result = await distribution.DistributeAsync(
                request.InstanceIds, request.Assignees, cancellationToken);
        }
        catch (DeviceLibraryException error)
        {
            return Results.BadRequest(error.Message);
        }

        int assigned = result.Items.Sum(item => item.Count);
        await audit.RecordAsync("device.distribute", owner, "device", null,
            $"批量铺开 {assigned} 台设备给 {result.Items.Count} 个学生"
            + (result.Unassigned.Count > 0 ? $"，{result.Unassigned.Count} 人没分到" : string.Empty),
            SourceIp(context), cancellationToken);
        return Results.Ok(result);
    }

    /// <summary>列出在读的学生账号，供教师点名。</summary>
    private static async Task<IResult> ListStudentsAsync(
        HttpContext context,
        DeviceDistributionService distribution,
        CancellationToken cancellationToken)
    {
        if (CurrentUserResolver.Resolve(context) is null)
        {
            return Results.Unauthorized();
        }

        if (!IsTeacher(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        return Results.Ok(await distribution.ListStudentsAsync(cancellationToken));
    }

    /// <summary>取消指派。设备回到共享池。</summary>
    private static async Task<IResult> UnassignAsync(
        HttpContext context,
        DeviceAssignmentRepository assignments,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        if (!IsTeacher(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        DeviceAssignRequest? request = await context.Request.ReadFromJsonAsync<DeviceAssignRequest>(cancellationToken);
        if (request is null || request.InstanceIds.Count == 0)
        {
            return Results.BadRequest("请提供至少一台设备。");
        }

        int count = await assignments.UnassignAsync(request.InstanceIds, cancellationToken);
        await audit.RecordAsync("device.unassign", owner, "device", null,
            $"取消指派 {count} 台设备", SourceIp(context), cancellationToken);
        return Results.Ok(new { unassigned = count });
    }

    /// <summary>把设备放进共享池。所有学生都能连，只读。</summary>
    private static async Task<IResult> AddToPoolAsync(
        HttpContext context,
        DeviceRepository repository,
        DeviceAssignmentRepository assignments,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        if (!IsTeacher(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        DevicePoolRequest? request = await context.Request.ReadFromJsonAsync<DevicePoolRequest>(cancellationToken);
        if (request is null || request.InstanceIds.Count == 0)
        {
            return Results.BadRequest("请提供至少一台设备。");
        }

        // 指派与共享池互斥：同一台设备不能既分给某个学生、又对所有人开放。
        // 反过来（指派时把设备从池里取出来）本来就拦得住，这里补上另一半。
        IReadOnlyList<DeviceAssignmentRow> held = await assignments.ListForInstancesAsync(
            request.InstanceIds, cancellationToken);
        if (held.Count > 0)
        {
            string who = string.Join('、', held
                .Select(row => row.AssigneeUserName)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal));
            return Results.BadRequest($"其中 {held.Count} 台已经指派给 {who}，先取消指派再放进共享池。");
        }

        int count = await repository.SetPoolStateAsync(request.InstanceIds, true, cancellationToken);
        await audit.RecordAsync("device.pool.add", owner, "device", null,
            $"{count} 台设备进入共享池", SourceIp(context), cancellationToken);
        return Results.Ok(new { inPool = count });
    }

    /// <summary>把设备从共享池取回库存。</summary>
    private static async Task<IResult> RemoveFromPoolAsync(
        HttpContext context,
        DeviceRepository repository,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        if (!IsTeacher(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        DevicePoolRequest? request = await context.Request.ReadFromJsonAsync<DevicePoolRequest>(cancellationToken);
        if (request is null || request.InstanceIds.Count == 0)
        {
            return Results.BadRequest("请提供至少一台设备。");
        }

        int count = await repository.SetPoolStateAsync(request.InstanceIds, false, cancellationToken);
        await audit.RecordAsync("device.pool.remove", owner, "device", null,
            $"{count} 台设备离开共享池", SourceIp(context), cancellationToken);
        return Results.Ok(new { removed = count });
    }

    /// <summary>列出共享池里的设备。</summary>
    private static async Task<IResult> ListPoolAsync(
        HttpContext context,
        DeviceRepository repository,
        CancellationToken cancellationToken)
    {
        if (CurrentUserResolver.Resolve(context) is null)
        {
            return Results.Unauthorized();
        }

        IReadOnlyList<DeviceInstanceRow> devices = await repository.ListPoolAsync(200, cancellationToken);
        return Results.Ok(devices.Select(ToSummary).ToList());
    }

    /// <summary>列出全部指派关系。</summary>
    private static async Task<IResult> ListAssignmentsAsync(
        HttpContext context,
        DeviceAssignmentRepository assignments,
        DeviceRepository repository,
        CancellationToken cancellationToken)
    {
        if (CurrentUserResolver.Resolve(context) is null)
        {
            return Results.Unauthorized();
        }

        IReadOnlyList<DeviceAssignmentRow> rows = await assignments.ListAllAsync(cancellationToken);
        List<DeviceAssignmentDto> result = [];
        foreach (DeviceAssignmentRow row in rows)
        {
            DeviceInstanceRow? device = await repository.FindAsync(row.InstanceId, cancellationToken);
            if (device is null)
            {
                continue;
            }

            result.Add(new DeviceAssignmentDto(
                device.Id, device.SerialNumber, device.DisplayName, device.Type, row.AssigneeUserName));
        }

        return Results.Ok(result);
    }

    /// <summary>列出配方。</summary>
    private static async Task<IResult> ListRecipesAsync(
        HttpContext context,
        DeviceRepository repository,
        CancellationToken cancellationToken)
    {
        if (CurrentUserResolver.Resolve(context) is null)
        {
            return Results.Unauthorized();
        }

        IReadOnlyList<DeviceRecipeRow> recipes = await repository.ListRecipesAsync(cancellationToken);
        return Results.Ok(recipes.Select(ToSummary).ToList());
    }

    /// <summary>保存配方。带 Id 是改，不带是新建。</summary>
    private static async Task<IResult> SaveRecipeAsync(
        HttpContext context,
        DeviceRepository repository,
        AuditService audit,
        CancellationToken cancellationToken,
        int? id = null)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        if (!IsTeacher(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        DeviceRecipeRequest? request = await context.Request.ReadFromJsonAsync<DeviceRecipeRequest>(cancellationToken);
        if (request is null || string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 128)
        {
            return Results.BadRequest("配方名称不能为空且不能超过 128 个字符。");
        }

        if (!TryValidateItems(request.Items, out string? error))
        {
            return Results.BadRequest(error);
        }

        string json = JsonSerializer.Serialize(request.Items, JsonOptions);
        await using IDbContextTransaction transaction = await audit.BeginTransactionAsync(cancellationToken);

        DeviceRecipeRow row;
        if (id is int recipeId)
        {
            row = await repository.UpdateRecipeAsync(recipeId, request.Name, json, cancellationToken)
                ?? throw new InvalidOperationException("配方不存在。");
        }
        else
        {
            row = await repository.CreateRecipeAsync(request.Name, json, owner, cancellationToken);
        }

        await audit.RecordAsync(id is null ? "device-recipe.create" : "device-recipe.update",
            owner, "device-recipe", row.Id.ToString(), request.Name, SourceIp(context), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Results.Ok(ToSummary(row));
    }

    /// <summary>删除配方。已派发的设备不受影响。</summary>
    private static async Task<IResult> DeleteRecipeAsync(
        int id,
        HttpContext context,
        DeviceRepository repository,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        if (!IsTeacher(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        bool deleted = await repository.DeleteRecipeAsync(id, cancellationToken);
        if (!deleted)
        {
            return Results.NotFound();
        }

        await audit.RecordAsync("device-recipe.delete", owner, "device-recipe", id.ToString(), null,
            SourceIp(context), cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> ExpandAsync(
        HttpContext context,
        DeviceLibraryService library,
        AuditService audit,
        string owner,
        IReadOnlyList<DeviceBatchItemDto> items,
        CancellationToken cancellationToken)
    {
        List<DeviceBatchItem> batch = items
            .Select(item => new DeviceBatchItem(item.Type, item.Count, item.Parameters))
            .ToList();

        try
        {
            IReadOnlyList<DeviceInstanceRow> created = await library.CreateBatchAsync(
                owner, batch, cancellationToken: cancellationToken);

            await audit.RecordAsync("device.create", owner, "device", null,
                $"创建 {created.Count} 台设备", SourceIp(context), cancellationToken);
            return Results.Ok(created.Select(ToSummary).ToList());
        }
        catch (DeviceLibraryException exception)
        {
            return Results.BadRequest(exception.Message);
        }
    }

    /// <summary>配方项的类型要存在，数量要正。</summary>
    private static bool TryValidateItems(IReadOnlyList<DeviceBatchItemDto> items, out string? error)
    {
        if (items.Count == 0)
        {
            error = "配方至少要有一项。";
            return false;
        }

        int total = 0;
        foreach (DeviceBatchItemDto item in items)
        {
            if (DeviceLibraryService.FindType(item.Type) is null)
            {
                error = $"未知的设备类型：{item.Type}。";
                return false;
            }

            if (item.Count <= 0)
            {
                error = $"{item.Type} 的数量必须是正整数。";
                return false;
            }

            total += item.Count;
        }

        if (total > DeviceLibraryService.MaxBatchSize)
        {
            error = $"单次最多创建 {DeviceLibraryService.MaxBatchSize} 台设备。";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>列出我自己的设备：被指派的可写，共享的只读。</summary>
    private static async Task<IResult> ListMyDevicesAsync(
        HttpContext context,
        DevicePointTableService pointTables,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        IReadOnlyList<MyDeviceDto> devices = await pointTables.BuildAsync(owner, SharedDeviceLimit, cancellationToken);
        return Results.Ok(devices);
    }

    /// <summary>每个学生纳入几台共享设备。</summary>
    private const int SharedDeviceLimit = 20;

    private static DeviceSummary ToSummary(DeviceInstanceRow row) => new(
        row.Id,
        row.Type,
        row.DisplayName,
        row.SerialNumber,
        row.Manufacturer,
        row.Model,
        row.State,
        row.OwnerId,
        row.Seed,
        DeviceLibraryService.ParseCalibration(row.CalibrationJson),
        row.CreatedAt);

    private static DeviceRecipeSummary ToSummary(DeviceRecipeRow row)
    {
        IReadOnlyList<DeviceBatchItemDto> items = [];
        try
        {
            items = JsonSerializer.Deserialize<DeviceBatchItemDto[]>(row.ItemsJson, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            // 配方是历史数据，读坏了也不该让整个列表挂掉。
        }

        return new DeviceRecipeSummary(row.Id, row.Name, row.OwnerId, items, row.UpdatedAt);
    }

    private static int ParseInt(string? value, int fallback) =>
        int.TryParse(value, out int result) ? result : fallback;

    private static string SourceIp(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? string.Empty;

    private static bool IsTeacher(HttpContext context) =>
        context.User.IsInRole(nameof(UserRole.Admin)) || context.User.IsInRole(nameof(UserRole.Teacher));
}
