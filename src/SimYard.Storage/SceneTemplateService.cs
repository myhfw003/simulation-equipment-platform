using Microsoft.EntityFrameworkCore;

namespace SimYard.Storage;

/// <summary>场景模板记录。模板本体以 JSON 文本保存。</summary>
public sealed class SceneTemplateRecord
{
    /// <summary>主键。</summary>
    public int Id { get; set; }

    /// <summary>模板名称。</summary>
    public required string Name { get; set; }

    /// <summary>数据结构版本，用于后续迁移。</summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>模板本体（JSON）。</summary>
    public required string Json { get; set; }

    /// <summary>创建者。</summary>
    public string OwnerId { get; set; } = string.Empty;

    /// <summary>是否对所有学生可见。</summary>
    public bool IsPublic { get; set; } = true;

    /// <summary>创建时间。</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>最后修改时间。</summary>
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>场景模板的存储服务。</summary>
public sealed class SceneTemplateService(AppDbContext database)
{
    /// <summary>列出全部模板。</summary>
    public async Task<IReadOnlyList<SceneTemplateRecord>> ListAsync(CancellationToken cancellationToken = default) =>
        await database.SceneTemplates
            .AsNoTracking()
            .OrderBy(template => template.Name)
            .ToListAsync(cancellationToken);

    /// <summary>按 Id 查找。</summary>
    public Task<SceneTemplateRecord?> FindAsync(int id, CancellationToken cancellationToken = default) =>
        database.SceneTemplates.FirstOrDefaultAsync(template => template.Id == id, cancellationToken);

    /// <summary>新建模板。</summary>
    public async Task<SceneTemplateRecord> CreateAsync(
        string name,
        int schemaVersion,
        string json,
        string ownerId,
        bool isPublic,
        CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var record = new SceneTemplateRecord
        {
            Name = name,
            SchemaVersion = schemaVersion,
            Json = json,
            OwnerId = ownerId,
            IsPublic = isPublic,
            CreatedAt = now,
            UpdatedAt = now,
        };

        database.SceneTemplates.Add(record);
        await database.SaveChangesAsync(cancellationToken);
        return record;
    }

    /// <summary>更新模板。</summary>
    public async Task<SceneTemplateRecord?> UpdateAsync(
        int id,
        string name,
        int schemaVersion,
        string json,
        bool isPublic,
        CancellationToken cancellationToken = default)
    {
        var record = await FindAsync(id, cancellationToken);
        if (record is null)
        {
            return null;
        }

        record.Name = name;
        record.SchemaVersion = schemaVersion;
        record.Json = json;
        record.IsPublic = isPublic;
        record.UpdatedAt = DateTimeOffset.UtcNow;

        await database.SaveChangesAsync(cancellationToken);
        return record;
    }

    /// <summary>删除模板。</summary>
    public async Task<bool> DeleteAsync(int id, CancellationToken cancellationToken = default)
    {
        var record = await FindAsync(id, cancellationToken);
        if (record is null)
        {
            return false;
        }

        database.SceneTemplates.Remove(record);
        await database.SaveChangesAsync(cancellationToken);
        return true;
    }
}
