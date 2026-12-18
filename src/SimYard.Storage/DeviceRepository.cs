using Microsoft.EntityFrameworkCore;

namespace SimYard.Storage;

/// <summary>设备实例的状态。</summary>
public static class DeviceInstanceState
{
    /// <summary>可派发。设备躺在库存里，还没分给任何人。</summary>
    public const string Available = "Available";

    /// <summary>
    /// 在共享池里。所有学生都能连，只读。
    /// </summary>
    /// <remarks>
    /// 共享池是教师显式维护的清单：只有点名放进来的设备才会出现在学生的实例里。
    /// 没放进来的设备留在库存里，谁都连不到。
    /// </remarks>
    public const string Shared = "Shared";

    /// <summary>已派发。已随某个运行实例发放，副本随实例存续。</summary>
    public const string Assigned = "Assigned";

    /// <summary>已退役。软删除：已派发的副本仍引用着它，物理删除会留下悬空引用。</summary>
    public const string Retired = "Retired";
}

/// <summary>
/// 设备实例。平台库存里的一台具体设备，有序列号与校准系数。
/// </summary>
/// <remarks>
/// 母本不绑定协议接入信息：协议接入是运行期的事，派发到某个运行实例时才分配站号。
/// </remarks>
public sealed class DeviceInstanceRow
{
    /// <summary>主键。</summary>
    public int Id { get; set; }

    /// <summary>类型名，对应场景构建器注册的类型。</summary>
    public required string Type { get; set; }

    /// <summary>显示名，如「温湿度变送器-07」。</summary>
    public required string DisplayName { get; set; }

    /// <summary>序列号，全局唯一。</summary>
    public required string SerialNumber { get; set; }

    /// <summary>厂商。类型档案里给的，创建时抄一份，改类型不影响存量设备。</summary>
    public string Manufacturer { get; set; } = string.Empty;

    /// <summary>型号。同上。</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>校准偏差，按点位名存 JSON：<c>{"temperature": 0.15}</c>。</summary>
    public string CalibrationJson { get; set; } = "{}";

    /// <summary>随机种子。决定噪声序列，个体差异的第二来源。</summary>
    public long Seed { get; set; }

    /// <summary>组件参数覆盖 JSON。实例化时与类型默认值合并。</summary>
    public string ParametersJson { get; set; } = "{}";

    /// <summary>空间位置 x，Unity 数字孪生用，单位米。</summary>
    public double? PositionX { get; set; }

    /// <summary>空间位置 y。</summary>
    public double? PositionY { get; set; }

    /// <summary>空间位置 z。</summary>
    public double? PositionZ { get; set; }

    /// <summary>来源配方 Id。手工创建的设备为 null。</summary>
    public int? RecipeId { get; set; }

    /// <summary>创建者（教师或管理员账号 Id）。</summary>
    public required string OwnerId { get; set; }

    /// <summary>状态，取值见 <see cref="DeviceInstanceState"/>。</summary>
    public string State { get; set; } = DeviceInstanceState.Available;

    /// <summary>创建时间。</summary>
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>设备配方。「类型 × 数量」的批量定义，用于一次性生成多个设备实例。</summary>
public sealed class DeviceRecipeRow
{
    /// <summary>主键。</summary>
    public int Id { get; set; }

    /// <summary>配方名称。</summary>
    public required string Name { get; set; }

    /// <summary>创建者。</summary>
    public required string OwnerId { get; set; }

    /// <summary>配方项 JSON，结构见 <see cref="DeviceRecipeItem"/>。</summary>
    public required string ItemsJson { get; set; }

    /// <summary>创建时间。</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>最后修改时间。</summary>
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>配方里的一项。</summary>
/// <param name="Type">设备类型名。</param>
/// <param name="Count">数量。</param>
/// <param name="Parameters">该类型的参数覆盖，应用于这一批的全部设备。</param>
public sealed record DeviceRecipeItem(
    string Type,
    int Count,
    IReadOnlyDictionary<string, double>? Parameters = null);

/// <summary>设备实例与配方的持久化。只做存取，不含设备类型的知识。</summary>
/// <remarks>
/// 展开配方、派生序列号与校准这些规则依赖设备类型目录，而类型目录在场景层。
/// 因此这一层只提供存取，规则由宿主侧的设备库服务承担。
/// </remarks>
public sealed class DeviceRepository(AppDbContext database)
{
    /// <summary>列出设备实例。</summary>
    /// <param name="type">按类型过滤，null 表示不限。</param>
    /// <param name="state">按状态过滤，null 表示不限。</param>
    /// <param name="skip">跳过的条数。</param>
    /// <param name="take">取多少条，上限 500。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task<IReadOnlyList<DeviceInstanceRow>> ListAsync(
        string? type = null,
        string? state = null,
        int skip = 0,
        int take = 100,
        CancellationToken cancellationToken = default)
    {
        IQueryable<DeviceInstanceRow> query = database.Devices.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(type))
        {
            query = query.Where(item => item.Type == type);
        }

        if (!string.IsNullOrWhiteSpace(state))
        {
            query = query.Where(item => item.State == state);
        }

        return await query
            .OrderBy(item => item.Id)
            .Skip(Math.Max(0, skip))
            .Take(Math.Clamp(take, 1, 500))
            .ToListAsync(cancellationToken);
    }

    /// <summary>统计设备实例数量，用于分页。</summary>
    public async Task<int> CountAsync(string? type = null, string? state = null, CancellationToken cancellationToken = default)
    {
        IQueryable<DeviceInstanceRow> query = database.Devices.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(type))
        {
            query = query.Where(item => item.Type == type);
        }

        if (!string.IsNullOrWhiteSpace(state))
        {
            query = query.Where(item => item.State == state);
        }

        return await query.CountAsync(cancellationToken);
    }

    /// <summary>按 Id 查找。</summary>
    public Task<DeviceInstanceRow?> FindAsync(int id, CancellationToken cancellationToken = default) =>
        database.Devices.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);

    /// <summary>按 Id 批量查找，按 Id 升序返回；找不到的 Id 不出现在结果里。</summary>
    public async Task<IReadOnlyList<DeviceInstanceRow>> ListByIdsAsync(
        IReadOnlyCollection<int> ids,
        CancellationToken cancellationToken = default)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        return await database.Devices
            .AsNoTracking()
            .Where(item => ids.Contains(item.Id))
            .OrderBy(item => item.Id)
            .ToListAsync(cancellationToken);
    }

    /// <summary>按序列号查找。</summary>
    public Task<DeviceInstanceRow?> FindBySerialNumberAsync(string serialNumber, CancellationToken cancellationToken = default) =>
        database.Devices.FirstOrDefaultAsync(item => item.SerialNumber == serialNumber, cancellationToken);

    /// <summary>列出待派发的设备（未退役）。</summary>
    public async Task<IReadOnlyList<DeviceInstanceRow>> ListAvailableAsync(
        string? type = null,
        int take = 500,
        CancellationToken cancellationToken = default) =>
        await database.Devices
            .AsNoTracking()
            .Where(item => item.State == DeviceInstanceState.Available)
            .Where(item => type == null || item.Type == type)
            .OrderBy(item => item.Id)
            .Take(Math.Clamp(take, 1, 500))
            .ToListAsync(cancellationToken);

    /// <summary>
    /// 把设备放进共享池，或从共享池取出来。
    /// </summary>
    /// <param name="instanceIds">设备 Id。</param>
    /// <param name="inPool">true 放进共享池，false 取回库存。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>改动了几台。</returns>
    public async Task<int> SetPoolStateAsync(
        IReadOnlyCollection<int> instanceIds,
        bool inPool,
        CancellationToken cancellationToken = default)
    {
        if (instanceIds.Count == 0)
        {
            return 0;
        }

        string target = inPool ? DeviceInstanceState.Shared : DeviceInstanceState.Available;
        return await database.Devices
            .Where(item => instanceIds.Contains(item.Id) && item.State != DeviceInstanceState.Retired)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.State, target), cancellationToken);
    }

    /// <summary>列出共享池里的设备。</summary>
    /// <param name="take">最多取几台。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task<IReadOnlyList<DeviceInstanceRow>> ListPoolAsync(
        int take = 200,
        CancellationToken cancellationToken = default) =>
        await database.Devices
            .AsNoTracking()
            .Where(item => item.State == DeviceInstanceState.Shared)
            .OrderBy(item => item.Id)
            .Take(Math.Clamp(take, 1, 500))
            .ToListAsync(cancellationToken);

    /// <summary>加入一批设备实例。不落库，由调用方决定何时 SaveChanges。</summary>
    public void AddRange(IEnumerable<DeviceInstanceRow> rows) => database.Devices.AddRange(rows);

    /// <summary>保存变更。</summary>
    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        database.SaveChangesAsync(cancellationToken);

    /// <summary>退役设备。已退役或找不到都返回 false。</summary>
    /// <param name="id">设备 Id。</param>
    /// <param name="ownerId">操作者账号 Id。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task<bool> RetireAsync(int id, string ownerId, CancellationToken cancellationToken = default)
    {
        DeviceInstanceRow? row = await database.Devices.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (row is null || row.State == DeviceInstanceState.Retired)
        {
            return false;
        }

        row.State = DeviceInstanceState.Retired;
        await database.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>更新一批设备的状态。</summary>
    public async Task MarkStateAsync(
        IReadOnlyCollection<int> ids,
        string state,
        CancellationToken cancellationToken = default)
    {
        if (ids.Count == 0)
        {
            return;
        }

        await database.Devices
            .Where(item => ids.Contains(item.Id))
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.State, state), cancellationToken);
    }

    /// <summary>列出配方。</summary>
    public async Task<IReadOnlyList<DeviceRecipeRow>> ListRecipesAsync(CancellationToken cancellationToken = default) =>
        await database.DeviceRecipes
            .AsNoTracking()
            .OrderBy(item => item.Name)
            .ToListAsync(cancellationToken);

    /// <summary>按 Id 查找配方。</summary>
    public Task<DeviceRecipeRow?> FindRecipeAsync(int id, CancellationToken cancellationToken = default) =>
        database.DeviceRecipes.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);

    /// <summary>新建配方。</summary>
    public async Task<DeviceRecipeRow> CreateRecipeAsync(
        string name,
        string itemsJson,
        string ownerId,
        CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var row = new DeviceRecipeRow
        {
            Name = name,
            ItemsJson = itemsJson,
            OwnerId = ownerId,
            CreatedAt = now,
            UpdatedAt = now,
        };

        database.DeviceRecipes.Add(row);
        await database.SaveChangesAsync(cancellationToken);
        return row;
    }

    /// <summary>更新配方。</summary>
    public async Task<DeviceRecipeRow?> UpdateRecipeAsync(
        int id,
        string name,
        string itemsJson,
        CancellationToken cancellationToken = default)
    {
        DeviceRecipeRow? row = await database.DeviceRecipes.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (row is null)
        {
            return null;
        }

        row.Name = name;
        row.ItemsJson = itemsJson;
        row.UpdatedAt = DateTimeOffset.UtcNow;
        await database.SaveChangesAsync(cancellationToken);
        return row;
    }

    /// <summary>删除配方。已派发的设备不受影响：它们记的是配方 Id，删配方只删定义。</summary>
    public async Task<bool> DeleteRecipeAsync(int id, CancellationToken cancellationToken = default)
    {
        DeviceRecipeRow? row = await database.DeviceRecipes.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (row is null)
        {
            return false;
        }

        database.DeviceRecipes.Remove(row);
        await database.SaveChangesAsync(cancellationToken);
        return true;
    }
}

/// <summary>设备指派。母本分给某个学生，学生创建运行实例时自动带上这批设备。</summary>
public sealed class DeviceAssignmentRow
{
    /// <summary>主键。</summary>
    public int Id { get; set; }

    /// <summary>被指派的设备实例 Id。</summary>
    public int InstanceId { get; set; }

    /// <summary>被指派的学生登录名。</summary>
    public required string AssigneeUserName { get; set; }

    /// <summary>指派时间。</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>设备实例。</summary>
    public DeviceInstanceRow? Instance { get; set; }
}

/// <summary>设备指派的存取。</summary>
public sealed class DeviceAssignmentRepository(AppDbContext database)
{
    /// <summary>把设备指派给某个学生。已被指派给别人的设备会被改派。</summary>
    /// <param name="instanceIds">设备 Id。</param>
    /// <param name="assigneeUserName">被指派的学生登录名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>实际指派成功的台数。</returns>
    public async Task<int> AssignAsync(
        IReadOnlyCollection<int> instanceIds,
        string assigneeUserName,
        CancellationToken cancellationToken = default)
    {
        if (instanceIds.Count == 0)
        {
            return 0;
        }

        List<DeviceAssignmentRow> existing = await database.DeviceAssignments
            .Where(item => instanceIds.Contains(item.InstanceId))
            .ToListAsync(cancellationToken);

        HashSet<int> known = existing.Select(item => item.InstanceId).ToHashSet();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        foreach (int id in instanceIds)
        {
            if (known.Contains(id))
            {
                continue;
            }

            database.DeviceAssignments.Add(new DeviceAssignmentRow
            {
                InstanceId = id,
                AssigneeUserName = assigneeUserName,
                CreatedAt = now,
            });
        }

        foreach (DeviceAssignmentRow row in existing)
        {
            row.AssigneeUserName = assigneeUserName;
        }

        // 指派与共享池互斥：被指派的设备从池里取出来，不再对所有人开放。
        await database.Devices
            .Where(item => instanceIds.Contains(item.Id) && item.State == DeviceInstanceState.Shared)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(item => item.State, DeviceInstanceState.Available),
                cancellationToken);

        await database.SaveChangesAsync(cancellationToken);
        return instanceIds.Count;
    }

    /// <summary>
    /// 一次给多个学生分别指派设备。整个分配只落一次库，中途出错不会出现半铺状态。
    /// </summary>
    /// <param name="groups">每个学生及其拿到的设备 Id。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>实际指派的台数。</returns>
    public async Task<int> AssignManyAsync(
        IReadOnlyList<KeyValuePair<string, IReadOnlyList<int>>> groups,
        CancellationToken cancellationToken = default)
    {
        List<int> allIds = groups.SelectMany(group => group.Value).Distinct().ToList();
        if (allIds.Count == 0)
        {
            return 0;
        }

        List<DeviceAssignmentRow> existing = await database.DeviceAssignments
            .Where(item => allIds.Contains(item.InstanceId))
            .ToListAsync(cancellationToken);

        Dictionary<int, DeviceAssignmentRow> byInstance = existing.ToDictionary(item => item.InstanceId);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        foreach (KeyValuePair<string, IReadOnlyList<int>> group in groups)
        {
            foreach (int id in group.Value)
            {
                if (byInstance.TryGetValue(id, out DeviceAssignmentRow? row))
                {
                    // 已有指派：改派给新的学生。同一台设备不会同时属于两个人。
                    row.AssigneeUserName = group.Key;
                    continue;
                }

                DeviceAssignmentRow added = new()
                {
                    InstanceId = id,
                    AssigneeUserName = group.Key,
                    CreatedAt = now,
                };
                database.DeviceAssignments.Add(added);
                byInstance[id] = added;
            }
        }

        // 指派与共享池互斥：被指派的设备从池里取出来，不再对所有人开放。
        await database.Devices
            .Where(item => allIds.Contains(item.Id) && item.State == DeviceInstanceState.Shared)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(item => item.State, DeviceInstanceState.Available),
                cancellationToken);

        await database.SaveChangesAsync(cancellationToken);
        return allIds.Count;
    }

    /// <summary>取消指派。设备回到库存，要共享得由教师重新放进共享池。</summary>
    /// <param name="instanceIds">设备 Id。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>取消掉的台数。</returns>
    public async Task<int> UnassignAsync(
        IReadOnlyCollection<int> instanceIds,
        CancellationToken cancellationToken = default)
    {
        if (instanceIds.Count == 0)
        {
            return 0;
        }

        List<DeviceAssignmentRow> rows = await database.DeviceAssignments
            .Where(item => instanceIds.Contains(item.InstanceId))
            .ToListAsync(cancellationToken);

        database.DeviceAssignments.RemoveRange(rows);
        await database.SaveChangesAsync(cancellationToken);
        return rows.Count;
    }

    /// <summary>列出这些设备上的指派关系。用来拦住「已指派的设备又进共享池」。</summary>
    public async Task<IReadOnlyList<DeviceAssignmentRow>> ListForInstancesAsync(
        IReadOnlyCollection<int> instanceIds,
        CancellationToken cancellationToken = default)
    {
        if (instanceIds.Count == 0)
        {
            return [];
        }

        return await database.DeviceAssignments
            .AsNoTracking()
            .Where(item => instanceIds.Contains(item.InstanceId))
            .ToListAsync(cancellationToken);
    }

    /// <summary>列出某个学生被指派的设备。</summary>
    public async Task<IReadOnlyList<DeviceInstanceRow>> ListAssignedAsync(
        string assigneeUserName,
        CancellationToken cancellationToken = default) =>
        await database.DeviceAssignments
            .AsNoTracking()
            .Where(item => item.AssigneeUserName == assigneeUserName)
            .Join(database.Devices.AsNoTracking(), item => item.InstanceId, device => device.Id,
                (assignment, device) => device)
            .OrderBy(device => device.Id)
            .ToListAsync(cancellationToken);

    /// <summary>列出所有指派关系。</summary>
    public async Task<IReadOnlyList<DeviceAssignmentRow>> ListAllAsync(CancellationToken cancellationToken = default)
    {
        // 排序放在内存里做：带比较器的 OrderBy 无法被 EF 翻译到 SQL，
        // 直接写进查询会在运行时抛异常。
        List<DeviceAssignmentRow> rows = await database.DeviceAssignments
            .AsNoTracking()
            .ToListAsync(cancellationToken);
        return rows
            .OrderBy(item => item.AssigneeUserName, StringComparer.Ordinal)
            .ThenBy(item => item.InstanceId)
            .ToList();
    }

    /// <summary>
    /// 列出共享池里的设备。
    /// </summary>
    /// <remarks>
    /// 共享池是教师显式维护的清单：只有放进来的设备才会出现在学生的实例里。
    /// 没放进来的设备留在库存里，谁都连不到。
    /// </remarks>
    /// <param name="take">最多取几台。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task<IReadOnlyList<DeviceInstanceRow>> ListSharedAsync(
        int take = 50,
        CancellationToken cancellationToken = default) =>
        await database.Devices
            .AsNoTracking()
            .Where(device => device.State == DeviceInstanceState.Shared)
            .OrderBy(device => device.Id)
            .Take(Math.Clamp(take, 0, 200))
            .ToListAsync(cancellationToken);
}
