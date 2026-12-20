using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SimYard.Storage;

namespace SimYard.Host.Simulation;

/// <summary>声明式恢复记录的存取。全部走短生命周期作用域，不长期持有数据库上下文。</summary>
public sealed class RunDeclarationStore(IServiceScopeFactory scopeFactory)
{
    /// <summary>列出全部声明（按 Id 升序）。</summary>
    public async Task<IReadOnlyList<RunDeclarationRow>> ListAsync(CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = scopeFactory.CreateScope();
        AppDbContext database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await database.RunDeclarations.AsNoTracking().OrderBy(row => row.Id).ToListAsync(cancellationToken);
    }

    /// <summary>新增声明，返回主键。</summary>
    public async Task<long> AddAsync(int sceneId, string name, string ownerId, string mode, DateTimeOffset createdAt,
        CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = scopeFactory.CreateScope();
        AppDbContext database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = new RunDeclarationRow { SceneId = sceneId, Name = name, OwnerId = ownerId, Mode = mode, CreatedAt = createdAt };
        database.RunDeclarations.Add(row);
        await database.SaveChangesAsync(cancellationToken);
        return row.Id;
    }


    /// <summary>记录声明当前对应的运行实例 Id（恢复后重新绑定）。</summary>
    public async Task SetRunIdAsync(long id, string runId, CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = scopeFactory.CreateScope();
        AppDbContext database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await database.RunDeclarations.Where(row => row.Id == id)
            .ExecuteUpdateAsync(setter => setter.SetProperty(row => row.RunId, runId), cancellationToken);
    }

    /// <summary>删除声明（实例被用户主动停止，或场景已不存在）。</summary>
    public async Task RemoveAsync(long id, CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = scopeFactory.CreateScope();
        AppDbContext database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await database.RunDeclarations.Where(row => row.Id == id).ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>新增一条声明并直接写入当前运行实例 Id（新建实例一次落库）。</summary>
    public async Task<RunDeclarationRow> AddAndBindAsync(int sceneId, string name, string ownerId, string mode,
        DateTimeOffset createdAt, string runId, CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = scopeFactory.CreateScope();
        AppDbContext database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = new RunDeclarationRow
        {
            SceneId = sceneId, Name = name, OwnerId = ownerId, Mode = mode, CreatedAt = createdAt, RunId = runId,
        };
        database.RunDeclarations.Add(row);
        await database.SaveChangesAsync(cancellationToken);
        return row;
    }

    /// <summary>给一条既有声明绑定运行实例 Id（恢复后写回新 Id）。</summary>
    public async Task BindRunAsync(long id, string runId, CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = scopeFactory.CreateScope();
        AppDbContext database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await database.RunDeclarations.Where(row => row.Id == id)
            .ExecuteUpdateAsync(setter => setter.SetProperty(row => row.RunId, runId), cancellationToken);
    }

    /// <summary>删除某个场景的全部声明（场景被删除时调用）。</summary>
    public async Task RemoveBySceneAsync(int sceneId, CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = scopeFactory.CreateScope();
        AppDbContext database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await database.RunDeclarations.Where(row => row.SceneId == sceneId).ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>删除不对应任何现存场景的声明（场景在别处被删后留下的孤立记录）。</summary>
    public async Task<int> RemoveOrphansAsync(CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = scopeFactory.CreateScope();
        AppDbContext database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        List<int> sceneIds = await database.Scenes.AsNoTracking().Select(scene => scene.Id).ToListAsync(cancellationToken);
        int removed = 0;
        foreach (RunDeclarationRow row in await database.RunDeclarations.ToListAsync(cancellationToken))
        {
            if (!sceneIds.Contains(row.SceneId))
            {
                database.RunDeclarations.Remove(row);
                removed++;
            }
        }

        if (removed > 0)
        {
            await database.SaveChangesAsync(cancellationToken);
        }

        return removed;
    }
}
