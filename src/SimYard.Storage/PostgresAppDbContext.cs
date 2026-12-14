using Microsoft.EntityFrameworkCore;

namespace SimYard.Storage;

/// <summary>
/// PostgreSQL 上下文。
/// </summary>
/// <remarks>
/// 单独一个上下文类型，是为了给 PostgreSQL 保留一套自己的迁移：
/// EF Core 的迁移是按 provider 生成的，SQLite 的 <c>INTEGER</c> 与
/// PostgreSQL 的 <c>integer</c> 不能混用一份迁移。
/// </remarks>
public sealed class PostgresAppDbContext(DbContextOptions<PostgresAppDbContext> options)
    : AppDbContext(options)
{
}
