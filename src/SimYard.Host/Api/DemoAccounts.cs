using SimYard.Host.Contracts;
using SimYard.Storage;

namespace SimYard.Host.Api;

/// <summary>
/// 开发环境的演示账号：仅在配置 <c>Demo:Enabled=true</c> 时创建三类角色各一个，
/// 登录页底部显示并支持点击直接登录。正式上线不配置该开关，这些账号就不会出现。
/// </summary>
/// <remarks>
/// 口令按固定值写在这里是为了登录页能一键填入；只在开发环境使用，生产环境启用前请确认无人可访问。
/// </remarks>
internal static class DemoAccounts
{
    /// <summary>演示账号列表：登录名、显示名、口令、角色。</summary>
    public static IReadOnlyList<DemoAccount> All { get; } =
    [
        new("stu_demo", "林晓", "Demo@SimYard-2026", UserRole.Student),
        new("tch_demo", "陈老师", "Demo@SimYard-2026", UserRole.Teacher),
        new("adm_demo", "吴老师", "Demo@SimYard-2026", UserRole.Admin),
    ];

    /// <summary>是否启用了演示账号。</summary>
    public static bool IsEnabled(IConfiguration configuration) =>
        configuration.GetValue<bool>("Demo:Enabled");

    /// <summary>
    /// 启动时调用：启用时补齐缺失的演示账号（已存在的不改口令），禁用时什么也不做。
    /// </summary>
    public static async Task EnsureAsync(
        IServiceProvider services,
        IConfiguration configuration,
        ILogger logger)
    {
        if (!IsEnabled(configuration))
        {
            return;
        }

        AccountService accounts = services.GetRequiredService<AccountService>();
        int created = 0;
        foreach (DemoAccount demo in All)
        {
            if (await accounts.CreateAsync(demo.UserName, demo.DisplayName, demo.Password, demo.Role, "演示"))
            {
                created++;
            }
        }

        if (created > 0)
        {
            logger.LogInformation("已创建 {Count} 个开发演示账号（Demo:Enabled=true）。正式上线请移除此配置。", created);
        }
    }

    /// <summary>给登录页用的演示账号清单；未启用时返回空列表。</summary>
    public static IReadOnlyList<DemoAccountDto> ToDto(IConfiguration configuration) =>
        IsEnabled(configuration)
            ? All.Select(demo => new DemoAccountDto(demo.UserName, demo.DisplayName, demo.Role.ToString(), demo.Password)).ToList()
            : [];
}

/// <summary>一个开发演示账号。</summary>
internal sealed record DemoAccount(string UserName, string DisplayName, string Password, UserRole Role);
