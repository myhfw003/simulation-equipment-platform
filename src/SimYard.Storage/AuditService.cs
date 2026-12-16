using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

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
    /// <summary>业务服务和审计在同一作用域共用数据库上下文；两笔写入必须一起提交。</summary>
    public Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default) =>
        database.Database.BeginTransactionAsync(cancellationToken);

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
            UserId = Limit(userId, 64),
            Action = action,
            TargetType = targetType,
            TargetId = Limit(targetId, 128),
            Detail = Limit(detail, 512),
            IpAddress = Limit(ipAddress, 64),
        });

        await database.SaveChangesAsync(cancellationToken);
    }

    // 来自请求的字段未必匹配 PostgreSQL 的列宽，截断时保留完整的 Unicode 字符。
    private static string Limit(string? value, int maximum)
    {
        if (value is null || value.Length <= maximum)
        {
            return value ?? string.Empty;
        }

        return value[..(char.IsHighSurrogate(value[maximum - 1]) ? maximum - 1 : maximum)];
    }

    /// <summary>
    /// 按条件查审计：动作（可按前缀）、操作者、时间范围，并分页。
    /// </summary>
    /// <remarks>
    /// 动作按前缀匹配时补一个点：<c>run</c> 命中 <c>run.pause</c>，不命中 <c>runaway</c>。
    /// </remarks>
    public async Task<(IReadOnlyList<AuditEntry> Items, int Total)> QueryAsync(
        string? action,
        string? actor,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int limit,
        int offset,
        CancellationToken cancellationToken = default)
    {
        IQueryable<AuditEntry> query = database.AuditEntries.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(action))
        {
            // 前缀按点分段：填 "run" 或 "run." 都命中 run.pause，但不命中 runaway。
            string prefix = action.Trim().TrimEnd('.');
            query = query.Where(entry => entry.Action == prefix || entry.Action.StartsWith(prefix + "."));
        }

        if (!string.IsNullOrWhiteSpace(actor))
        {
            string name = actor.Trim();
            query = query.Where(entry => entry.UserId == name);
        }

        if (from is { } start)
        {
            query = query.Where(entry => entry.OccurredAt >= start.UtcDateTime);
        }

        if (to is { } end)
        {
            query = query.Where(entry => entry.OccurredAt <= end.UtcDateTime);
        }

        int total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(entry => entry.OccurredAt)
            .ThenByDescending(entry => entry.Id)
            .Skip(offset)
            .Take(limit)
            .ToListAsync(cancellationToken);
        return (items, total);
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
