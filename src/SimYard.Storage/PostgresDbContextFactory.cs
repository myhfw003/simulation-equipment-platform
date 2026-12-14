using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace SimYard.Storage;

/// <summary>PostgreSQL 上下文的设计时工厂。用于生成 PostgreSQL 专属的迁移。</summary>
public sealed class PostgresDbContextFactory : IDesignTimeDbContextFactory<PostgresAppDbContext>
{
    /// <inheritdoc />
    public PostgresAppDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<PostgresAppDbContext>();
        builder.UseNpgsql("Host=localhost;Database=simyard;Username=postgres;Password=postgres");
        return new PostgresAppDbContext(builder.Options);
    }
}
