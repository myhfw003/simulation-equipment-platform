using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace SimYard.Storage;

/// <summary>数据库配置。</summary>
public sealed record DatabaseOptions
{
    /// <summary>数据库类型：<c>Sqlite</c> 或 <c>PostgreSql</c>。</summary>
    public string Provider { get; init; } = "Sqlite";

    /// <summary>连接字符串。</summary>
    public string ConnectionString { get; init; } = "Data Source=simyard.db";

    /// <summary>是否使用 PostgreSQL。</summary>
    public bool UsePostgreSql =>
        Provider.Equals("PostgreSql", StringComparison.OrdinalIgnoreCase)
        || Provider.Equals("Postgres", StringComparison.OrdinalIgnoreCase)
        || Provider.Equals("Npgsql", StringComparison.OrdinalIgnoreCase);
}

/// <summary>存储层的注册扩展。</summary>
public static class StorageServiceCollectionExtensions
{
    /// <summary>注册数据库上下文与账号服务。</summary>
    public static IServiceCollection AddSimYardStorage(
        this IServiceCollection services,
        DatabaseOptions options)
    {
        if (options.UsePostgreSql)
        {
            // PostgreSQL 用自己的上下文与自己的迁移：迁移是按 provider 生成的，
            // SQLite 的 INTEGER 与 PostgreSQL 的 integer 不能共用一份。
            services.AddDbContext<PostgresAppDbContext>(builder => builder.UseNpgsql(options.ConnectionString));
            services.AddScoped<AppDbContext>(provider => provider.GetRequiredService<PostgresAppDbContext>());
        }
        else
        {
            services.AddDbContext<AppDbContext>(builder => builder.UseSqlite(options.ConnectionString));
        }

        services.AddScoped<AccountService>();
        services.AddScoped<SceneTemplateService>();
        return services;
    }

    /// <summary>按配置装配 DbContext。测试里也直接用这个方法。</summary>
    public static void Configure(DbContextOptionsBuilder builder, DatabaseOptions options)
    {
        if (options.UsePostgreSql)
        {
            builder.UseNpgsql(options.ConnectionString);
        }
        else
        {
            builder.UseSqlite(options.ConnectionString);
        }
    }
}
