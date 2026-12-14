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
        if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrEmpty(password))
        {
            return false;
        }

        if (await database.Users.AnyAsync(user => user.UserName == userName, cancellationToken))
        {
            return false;
        }

        database.Users.Add(new UserAccount
        {
            UserName = userName.Trim(),
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? userName.Trim() : displayName.Trim(),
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

    /// <summary>批量导入账号。已存在的登录名跳过，格式错误的行计入失败数。</summary>
    public async Task<ImportResult> ImportAsync(
        IEnumerable<AccountImportRow> rows,
        CancellationToken cancellationToken = default)
    {
        var created = 0;
        var skipped = 0;
        var failed = 0;

        var existing = await database.Users
            .Select(user => user.UserName)
            .ToListAsync(cancellationToken);

        var known = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.UserName) || string.IsNullOrEmpty(row.Password))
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

    /// <summary>修改密码。</summary>
    public async Task<bool> SetPasswordAsync(
        string userName,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        var user = await FindAsync(userName, cancellationToken);
        if (user is null || string.IsNullOrEmpty(newPassword))
        {
            return false;
        }

        user.PasswordHash = PasswordHasher.Hash(newPassword);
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

    /// <summary>账号数。</summary>
    public Task<int> CountAsync(CancellationToken cancellationToken = default) =>
        database.Users.CountAsync(cancellationToken);
}
