using Microsoft.EntityFrameworkCore;

namespace SimYard.Storage;

/// <summary>一条审计记录。</summary>
public sealed class AuditEntry
{
    /// <summary>主键。</summary>
    public int Id { get; set; }

    /// <summary>
    /// 发生时间。用 DateTime 而不是 DateTimeOffset：SQLite 不支持按
    /// DateTimeOffset 排序，而审计记录最常用的就是「按时间倒序」。
    /// </summary>
    public DateTime OccurredAt { get; set; }

    /// <summary>操作者。未登录或解析不出身份时为空。</summary>
    public string UserId { get; set; } = string.Empty;

    /// <summary>操作名，如 run.create / auth.login。</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>操作对象类型，如 run / user / scene-template。</summary>
    public string TargetType { get; set; } = string.Empty;

    /// <summary>操作对象 Id。</summary>
    public string TargetId { get; set; } = string.Empty;

    /// <summary>补充说明。</summary>
    public string Detail { get; set; } = string.Empty;

    /// <summary>来源 IP。</summary>
    public string IpAddress { get; set; } = string.Empty;
}

/// <summary>审计服务。记录谁在什么时候做了什么。</summary>
public sealed class AuditService(AppDbContext database)
{
    /// <summary>记一条。</summary>
    public async Task RecordAsync(
        string action,
        string? userId,
        string targetType,
        string? targetId,
        string? detail = null,
        string? ipAddress = null,
        CancellationToken cancellationToken = default)
    {
        database.AuditEntries.Add(new AuditEntry
        {
            OccurredAt = DateTime.UtcNow,
            UserId = userId ?? string.Empty,
            Action = action,
            TargetType = targetType,
            TargetId = targetId ?? string.Empty,
            Detail = detail ?? string.Empty,
            IpAddress = ipAddress ?? string.Empty,
        });

        await database.SaveChangesAsync(cancellationToken);
    }

    /// <summary>按时间倒序查最近的记录。</summary>
    public async Task<IReadOnlyList<AuditEntry>> ListAsync(
        int take = 200,
        CancellationToken cancellationToken = default) =>
        await database.AuditEntries
            .AsNoTracking()
            .OrderByDescending(entry => entry.OccurredAt)
            .Take(Math.Clamp(take, 1, 1000))
            .ToListAsync(cancellationToken);
}
