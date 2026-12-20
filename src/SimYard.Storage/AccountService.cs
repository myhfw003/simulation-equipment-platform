using Microsoft.EntityFrameworkCore;

namespace SimYard.Storage;

/// <summary>批量导入的一行账号。</summary>
/// <param name="UserName">登录名。</param>
/// <param name="DisplayName">显示名。</param>
/// <param name="Password">初始密码。</param>
/// <param name="Role">角色。</param>
public sealed record AccountImportRow(string UserName, string DisplayName, string Password, UserRole Role);

/// <summary>批量导入的结果。</summary>
/// <param name="Created">新建的账号数。</param>
/// <param name="Skipped">因登录名已存在而跳过的行数。</param>
/// <param name="Failed">格式错误而未导入的行数。</param>
public sealed record ImportResult(int Created, int Skipped, int Failed);

/// <summary>
/// 账号服务。密码只以哈希形式落库，验证用固定时间比较。
/// </summary>
public sealed class AccountService(AppDbContext database)
{
    /// <summary>按登录名查找。</summary>
    public Task<UserAccount?> FindAsync(string userName, CancellationToken cancellationToken = default) =>
        database.Users.FirstOrDefaultAsync(user => user.UserName == userName, cancellationToken);

    /// <summary>列出全部账号。</summary>
    public async Task<IReadOnlyList<UserAccount>> ListAsync(CancellationToken cancellationToken = default) =>
        await database.Users.AsNoTracking().OrderBy(user => user.UserName).ToListAsync(cancellationToken);

    /// <summary>创建一个账号。登录名重复时返回 false。</summary>
    public async Task<bool> CreateAsync(
        string userName,
        string displayName,
        string password,
        UserRole role,
        string source = "手工",
        CancellationToken cancellationToken = default)
    {
        string name = userName.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrEmpty(password))
        {
            return false;
        }

        // 查重与落库用的是同一个登录名：先裁空白再查，否则 " admin" 会查不到 "admin"，
        // 落库时却撞唯一索引。
        if (await database.Users.AnyAsync(user => user.UserName == name, cancellationToken))
        {
            return false;
        }

        database.Users.Add(new UserAccount
        {
            UserName = name,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? name : displayName.Trim(),
            PasswordHash = PasswordHasher.Hash(password),
            Role = role,
            CreatedAt = DateTimeOffset.UtcNow,
            Source = source,
        });

        await database.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>校验登录。密码错误与账号不存在返回同样的结果，避免暴露账号是否存在。</summary>
    public async Task<UserAccount?> ValidateAsync(
        string userName,
        string password,
        CancellationToken cancellationToken = default)
    {
        var user = await FindAsync(userName, cancellationToken);

        if (user is null || !user.IsActive)
        {
            return null;
        }

        return PasswordHasher.Verify(password, user.PasswordHash) ? user : null;
    }

    /// <summary>允许授予的角色。未知角色一律拒绝，教师只能导入学生。</summary>
    public static bool CanImportRole(UserRole actor, UserRole target) => actor switch
    {
        UserRole.Admin => target is UserRole.Admin or UserRole.Teacher or UserRole.Student,
        UserRole.Teacher => target is UserRole.Student,
        _ => false,
    };

    /// <summary>批量导入账号。已存在的登录名跳过，格式错误、角色不允许的行计入失败数。</summary>
    public async Task<ImportResult> ImportAsync(
        IEnumerable<AccountImportRow> rows,
        UserRole actor,
        CancellationToken cancellationToken = default)
    {
        var created = 0;
        var skipped = 0;
        var failed = 0;

        var existing = await database.Users
            .Select(user => user.UserName)
            .ToListAsync(cancellationToken);

        // 与登录、唯一索引保持一致：大小写不同就是不同账号。
        var known = new HashSet<string>(existing, StringComparer.Ordinal);

        foreach (var row in rows)
        {
            if (!CanImportRole(actor, row.Role) || string.IsNullOrWhiteSpace(row.UserName)
                || string.IsNullOrWhiteSpace(row.Password) || row.UserName.Trim().Length > 64
                || row.DisplayName.Trim().Length > 64)
            {
                failed++;
                continue;
            }

            var userName = row.UserName.Trim();
            if (!known.Add(userName))
            {
                skipped++;
                continue;
            }

            database.Users.Add(new UserAccount
            {
                UserName = userName,
                DisplayName = string.IsNullOrWhiteSpace(row.DisplayName) ? userName : row.DisplayName.Trim(),
                PasswordHash = PasswordHasher.Hash(row.Password),
                Role = row.Role,
                CreatedAt = DateTimeOffset.UtcNow,
                Source = "导入",
            });

            created++;
        }

        await database.SaveChangesAsync(cancellationToken);
        return new ImportResult(created, skipped, failed);
    }

    /// <summary>校验原密码后修改。并发改密时只允许第一个更新成功。</summary>
    public async Task<bool> ChangePasswordAsync(
        string userName,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        UserAccount? user = await ValidateAsync(userName, currentPassword, cancellationToken);
        if (user is null || string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 12
            || newPassword == currentPassword)
        {
            return false;
        }

        string nextHash = PasswordHasher.Hash(newPassword);
        return await database.Users
            .Where(item => item.Id == user.Id && item.IsActive && item.PasswordHash == user.PasswordHash)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.PasswordHash, nextHash), cancellationToken) == 1;
    }

    /// <summary>单独设定某账号的运行实例上限（0 = 不限，null = 恢复沿用全局默认）。账号不存在返回 false。</summary>
    public async Task<bool> SetRunQuotaAsync(string userName, int? quota, CancellationToken cancellationToken = default)
    {
        if (quota is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(quota));
        }

        var user = await FindAsync(userName, cancellationToken);
        if (user is null)
        {
            return false;
        }

        user.RunQuota = quota;
        await database.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>启用或停用账号。</summary>
    public async Task<bool> SetActiveAsync(
        string userName,
        bool isActive,
        CancellationToken cancellationToken = default)
    {
        var user = await FindAsync(userName, cancellationToken);
        if (user is null)
        {
            return false;
        }

        user.IsActive = isActive;
        await database.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// 管理员重置口令。不需要原口令，但新口令同样要求至少 12 位。
    /// </summary>
    /// <remarks>
    /// 口令哈希变了，登录票据里的会话版本随之变化，旧会话在下一次请求时失效。
    /// </remarks>
    public async Task<bool> ResetPasswordAsync(
        string userName,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 12)
        {
            return false;
        }

        UserAccount? user = await FindAsync(userName, cancellationToken);
        if (user is null)
        {
            return false;
        }

        string nextHash = PasswordHasher.Hash(newPassword);
        return await database.Users
            .Where(item => item.Id == user.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.PasswordHash, nextHash), cancellationToken) == 1;
    }

    /// <summary>账号数。</summary>
    public Task<int> CountAsync(CancellationToken cancellationToken = default) =>
        database.Users.CountAsync(cancellationToken);
}
