using SimYard.Storage;

namespace SimYard.Host.Api;

/// <summary>仅在空库创建首个管理员。配置不是现有账号的改密通道。</summary>
internal static class AdminBootstrap
{
    public static async Task InitializeAsync(
        IServiceProvider services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        AccountService accounts = services.GetRequiredService<AccountService>();
        if (await accounts.CountAsync() != 0)
        {
            return;
        }

        string? password = configuration["Database:AdminPassword"];
        if (string.IsNullOrWhiteSpace(password))
        {
            throw new InvalidOperationException(
                $"当前环境 {environment.EnvironmentName} 的空库需要显式配置 Database:AdminPassword。");
        }

        // 与本人改密同一口径：初始口令是管理员账号的起点，不能比后续改密更弱。
        if (password.Length < 12)
        {
            throw new InvalidOperationException("初始管理员口令至少 12 个字符。");
        }

        if (!await accounts.CreateAsync("admin", "管理员", password, UserRole.Admin, "初始化"))
        {
            throw new InvalidOperationException("未能初始化管理员账号，请检查数据库状态。");
        }

        services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(AdminBootstrap))
            .LogInformation("已创建初始管理员。请移除初始化配置；后续改密请登录后使用自助改密接口。");
    }
}
