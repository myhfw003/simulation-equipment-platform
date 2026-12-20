using Microsoft.EntityFrameworkCore;

namespace SimYard.Storage;

/// <summary>
/// 场景。一个可运行的虚拟环境：过程底座 + 若干种设备，各有不同数量。
/// </summary>
/// <remarks>
/// 场景本身不含设备实例：设备在展开成实例时按清单生成，每台有自己的序列号与校准偏差。
/// </remarks>
public sealed class SceneRow
{
    /// <summary>主键。</summary>
    public int Id { get; set; }

    /// <summary>场景名称。</summary>
    public required string Name { get; set; }

    /// <summary>用途说明。</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>创建者账号 Id。</summary>
    public required string OwnerId { get; set; }

    /// <summary>是否公开。公开的场景进「场景库」，人人可展开，只有作者能改。</summary>
    public bool IsPublic { get; set; }

    /// <summary>过程底座类型，如 <c>GreenhouseProcess</c>。</summary>
    public required string ProcessType { get; set; }

    /// <summary>过程参数 JSON，键为参数名。</summary>
    public string ProcessJson { get; set; } = "{}";

    /// <summary>设备清单 JSON：类型 × 数量 × 参数覆盖。</summary>
    public string DevicesJson { get; set; } = "[]";

    /// <summary>室外条件 JSON。</summary>
    public string OutdoorJson { get; set; } = "{}";

    /// <summary>剧本故障 JSON：引用「第几组第几台」。</summary>
    public string FaultsJson { get; set; } = "[]";

    /// <summary>仿真起始时刻，格式 <c>HH:mm:ss</c>。</summary>
    public string StartTime { get; set; } = "08:00:00";

    /// <summary>仿真步长（秒）。</summary>
    public double StepSeconds { get; set; } = 0.1;

    /// <summary>创建时间。</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>最后修改时间。</summary>
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>场景实例。一次展开的记录：哪个场景、给谁用、展开了哪些设备。</summary>
public sealed class SceneInstanceRow
{
    /// <summary>主键。</summary>
    public int Id { get; set; }

    /// <summary>来源场景 Id。</summary>
    public int SceneId { get; set; }

    /// <summary>实例名称。</summary>
    public required string Name { get; set; }

    /// <summary>拥有者账号 Id。</summary>
    public required string OwnerId { get; set; }

    /// <summary>使用方式：<c>Independent</c> 每人一份独立副本，<c>Shared</c> 一份共享。</summary>
    public required string Mode { get; set; }

    /// <summary>运行实例 Id。运行状态在内存里，这里只留索引。</summary>
    public string RunId { get; set; } = string.Empty;

    /// <summary>设备清单 JSON：序列号、类型、显示名。</summary>
    public string DevicesJson { get; set; } = "[]";

    /// <summary>是否保留展开明细。明细是展开那一刻的快照，场景之后怎么改都不影响它。</summary>
    public bool PersistExpansion { get; set; } = true;

    /// <summary>展开明细 JSON：每台设备一行，含它占的地址段。</summary>
    public string ExpansionJson { get; set; } = "[]";

    /// <summary>参与者登录名 JSON 数组。共享实例的同伙：与创建者同权。</summary>
    public string ParticipantsJson { get; set; } = "[]";

    /// <summary>邀请码哈希。邀请码本身只在生成时给创建者看一次，库里只留哈希。</summary>
    public string? InviteCodeHash { get; set; }

    /// <summary>创建时间。</summary>
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>场景的用法：独立副本还是共享一份。</summary>
public static class SceneInstanceMode
{
    /// <summary>独立副本。每个使用者各开一套，设备与站号互不干扰。</summary>
    public const string Independent = "Independent";

    /// <summary>共享一份。多人连同一个实例，看到的是同一套设备。</summary>
    public const string Shared = "Shared";
}

/// <summary>场景与场景实例的持久化。只做存取，不含设备类型的知识。</summary>
public sealed class SceneRepository(AppDbContext database)
{
    /// <summary>在一个数据库事务里执行一组写操作：全部成功才提交，任何异常都回滚。</summary>
    public async Task<T> InTransactionAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken = default)
    {
        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction =
            await database.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            T result = await action();
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>列出某人可见的场景：公开的场景库，加上自己私有的。</summary>
    public async Task<IReadOnlyList<SceneRow>> ListVisibleAsync(
        string ownerId,
        CancellationToken cancellationToken = default) =>
        await database.Scenes
            .AsNoTracking()
            .Where(scene => scene.IsPublic || scene.OwnerId == ownerId)
            .OrderBy(scene => scene.Id)
            .ToListAsync(cancellationToken);

    /// <summary>列出全部场景（含私有），备份导出用。</summary>
    public async Task<IReadOnlyList<SceneRow>> ListAllAsync(CancellationToken cancellationToken = default) =>
        await database.Scenes
            .AsNoTracking()
            .OrderBy(scene => scene.Id)
            .ToListAsync(cancellationToken);

    /// <summary>按 Id 查找场景。</summary>
    public Task<SceneRow?> FindAsync(int id, CancellationToken cancellationToken = default) =>
        database.Scenes.FirstOrDefaultAsync(scene => scene.Id == id, cancellationToken);

    /// <summary>新增场景。</summary>
    public async Task<SceneRow> CreateAsync(SceneRow scene, CancellationToken cancellationToken = default)
    {
        database.Scenes.Add(scene);
        await database.SaveChangesAsync(cancellationToken);
        return scene;
    }

    /// <summary>更新场景。返回 false 表示场景不存在。</summary>
    public async Task<bool> UpdateAsync(SceneRow scene, CancellationToken cancellationToken = default)
    {
        SceneRow? existing = await database.Scenes.FirstOrDefaultAsync(item => item.Id == scene.Id, cancellationToken);
        if (existing is null)
        {
            return false;
        }

        existing.Name = scene.Name;
        existing.Description = scene.Description;
        existing.IsPublic = scene.IsPublic;
        existing.ProcessType = scene.ProcessType;
        existing.ProcessJson = scene.ProcessJson;
        existing.DevicesJson = scene.DevicesJson;
        existing.OutdoorJson = scene.OutdoorJson;
        existing.FaultsJson = scene.FaultsJson;
        existing.StartTime = scene.StartTime;
        existing.StepSeconds = scene.StepSeconds;
        existing.UpdatedAt = scene.UpdatedAt;
        await database.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>删除场景。已有实例的场景也能删：实例已经展开完毕，不再依赖场景。</summary>
    public async Task<bool> DeleteAsync(int id, CancellationToken cancellationToken = default)
    {
        SceneRow? scene = await database.Scenes.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (scene is null)
        {
            return false;
        }

        database.Scenes.Remove(scene);
        await database.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>新增场景实例。</summary>
    public async Task<SceneInstanceRow> AddInstanceAsync(
        SceneInstanceRow instance,
        CancellationToken cancellationToken = default)
    {
        database.SceneInstances.Add(instance);
        await database.SaveChangesAsync(cancellationToken);
        return instance;
    }

    /// <summary>列出全部场景实例。可见性（归属者或参与者）由服务层判断。</summary>
    public async Task<IReadOnlyList<SceneInstanceRow>> ListAllInstancesAsync(
        CancellationToken cancellationToken = default) =>
        await database.SceneInstances
            .AsNoTracking()
            .OrderBy(instance => instance.Id)
            .ToListAsync(cancellationToken);

    /// <summary>按 Id 查找场景实例。</summary>
    public Task<SceneInstanceRow?> FindInstanceAsync(int id, CancellationToken cancellationToken = default) =>
        database.SceneInstances.FirstOrDefaultAsync(instance => instance.Id == id, cancellationToken);

    /// <summary>列出全部共享实例。按邀请码加入时要一个个比对。</summary>
    public async Task<IReadOnlyList<SceneInstanceRow>> ListSharedAsync(CancellationToken cancellationToken = default) =>
        await database.SceneInstances
            .AsNoTracking()
            .Where(instance => instance.Mode == SceneInstanceMode.Shared)
            .OrderBy(instance => instance.Id)
            .ToListAsync(cancellationToken);

    /// <summary>按运行实例 Id 查找场景实例。</summary>
    public Task<SceneInstanceRow?> FindInstanceByRunAsync(string runId, CancellationToken cancellationToken = default) =>
        database.SceneInstances.FirstOrDefaultAsync(instance => instance.RunId == runId, cancellationToken);

    /// <summary>写入参与者名单与邀请码哈希。</summary>
    public async Task SaveInstanceAsync(SceneInstanceRow instance, CancellationToken cancellationToken = default)
    {
        SceneInstanceRow? existing = await database.SceneInstances
            .FirstOrDefaultAsync(item => item.Id == instance.Id, cancellationToken);
        if (existing is null)
        {
            return;
        }

        existing.ParticipantsJson = instance.ParticipantsJson;
        existing.InviteCodeHash = instance.InviteCodeHash;
        await database.SaveChangesAsync(cancellationToken);
    }
}
