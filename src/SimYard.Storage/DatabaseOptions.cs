using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace SimYard.Storage;

/// <summary>数据库配置。</summary>
public sealed record DatabaseOptions
{
    /// <summary>数据库类型：<c>Sqlite</c> 或 <c>PostgreSql</c>。</summary>
    public string Provider { get; init; } = "Sqlite";

    /// <summary>连接字符串。</summary>
    public string ConnectionString { get; init; } = "Data Source=simyard.db";

    /// <summary>
    /// 给 SQLite 连接串补上忙等待：并发写入时先等锁，而不是立刻抛 SQLITE_BUSY。
    /// </summary>
    /// <remarks>
    /// 分隔符必须是分号。用空格的话，连接串解析会把「Default Timeout=30」
    /// 一起算进 Data Source，数据库文件会顶着这个名字建出来，忙等待也没生效。
    /// </remarks>
    public static string WithBusyTimeout(string connection)
    {
        string trimmed = connection.TrimEnd();
        if (trimmed.Contains("Default Timeout", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        return trimmed + (trimmed.EndsWith(';') ? "" : ";") + "Default Timeout=30";
    }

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
    /// <param name="services">服务集合。</param>
    /// <param name="usePostgreSql">是否用 PostgreSQL。</param>
    /// <remarks>
    /// <para>provider 在注册时就要定下来：EF Core 的迁移是按 provider 生成的，
    /// PostgreSQL 用自己的上下文与自己的迁移。</para>
    /// <para>连接串则在服务解析时才读。Program 顶层读 builder.Configuration
    /// 拿不到宿主构建后追加的配置源（集成测试就是通过 ConfigureAppConfiguration
    /// 注入的），而连接串恰恰是每个测试都不一样的那个。</para>
    /// </remarks>
    public static IServiceCollection AddSimYardStorage(this IServiceCollection services, bool usePostgreSql)
    {
        if (usePostgreSql)
        {
            services.AddDbContext<PostgresAppDbContext>((provider, builder) =>
                builder.UseNpgsql(ConnectionString(provider)));
            services.AddScoped<AppDbContext>(provider => provider.GetRequiredService<PostgresAppDbContext>());
        }
        else
        {
            services.AddDbContext<AppDbContext>((provider, builder) =>
                builder.UseSqlite(SqliteConnectionString(provider)));
        }

        services.AddScoped<AccountService>();
        services.AddScoped<SceneTemplateService>();
        services.AddScoped<DeviceRepository>();
        services.AddScoped<DeviceAssignmentRepository>();
        services.AddScoped<SceneRepository>();
        services.AddScoped<LessonPublicationService>();
        services.AddScoped<ExperimentLedger>();
        services.AddScoped<AuditService>();
        services.AddScoped<SceneTypeRenameService>();
        return services;
    }

    private static string ConnectionString(IServiceProvider provider)
    {
        var configuration = provider.GetRequiredService<IConfiguration>();
        return configuration.GetConnectionString("SimYard") ?? "Data Source=simyard.db";
    }

    /// <summary>
    /// SQLite 的连接串补上忙等待：并发写入时先等锁，而不是立刻抛 SQLITE_BUSY。
    /// WAL 模式在启动时用 PRAGMA 打开（见 <c>Program</c> 的数据库初始化）。
    /// </summary>
    private static string SqliteConnectionString(IServiceProvider provider) =>
        DatabaseOptions.WithBusyTimeout(ConnectionString(provider));
}
