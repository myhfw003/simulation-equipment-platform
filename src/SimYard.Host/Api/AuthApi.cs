using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.VisualBasic.FileIO;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using SimYard.Host.Contracts;
using SimYard.Storage;

namespace SimYard.Host.Api;

/// <summary>认证与账号管理接口。契约见 <c>docs/02-架构设计.md</c> §7.1。</summary>
public static class AuthApi
{
    private const string SessionVersion = "simyard:session-version";
    private sealed record PasswordChange(string CurrentPassword, string NewPassword);

    /// <summary>把认证相关接口挂到应用上。</summary>
    public static void MapAuthEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api");

        group.MapPost("/auth/login", LoginAsync);
        group.MapPost("/auth/logout", LogoutAsync);
        group.MapPost("/auth/change-password", ChangePasswordAsync).RequireAuthorization();
        group.MapGet("/me", GetMe);
        // .NET 10 没有 RequireRole 端点扩展，用 AuthorizeAttribute 指定角色。
        group.MapGet("/admin/audit", ListAudit)
            .RequireAuthorization(new AuthorizeAttribute { Roles = nameof(UserRole.Admin) });
        group.MapGet("/admin/users", ListUsers)
            .RequireAuthorization(new AuthorizeAttribute { Roles = UserRole.Admin.ToString() });
        group.MapPost("/admin/users/import", ImportUsers)
            .RequireAuthorization(new AuthorizeAttribute
            {
                Roles = $"{UserRole.Admin},{UserRole.Teacher}",
            });
    }

    private static async Task<IResult> LoginAsync(
        HttpContext context,
        AccountService accounts,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        var request = await context.Request.ReadFromJsonAsync<LoginRequest>(cancellationToken);

        if (request is null || string.IsNullOrWhiteSpace(request.UserName))
        {
            return Results.BadRequest();
        }

        var user = await accounts.ValidateAsync(request.UserName, request.Password ?? string.Empty, cancellationToken);
        if (user is null)
        {
            // 账号不存在与密码错误返回同样的结果，不暴露账号是否存在。
            await audit.RecordAsync(
                "auth.login.failed",
                request.UserName,
                "user",
                request.UserName,
                "用户名或密码错误",
                SourceIp(context),
                cancellationToken);

            return Results.Unauthorized();
        }

        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, user.UserName),
                new Claim(ClaimTypes.Name, user.UserName),
                new Claim(ClaimTypes.GivenName, user.DisplayName),
                new Claim(ClaimTypes.Role, user.Role.ToString()),
                new Claim(SessionVersion, VersionOf(user)),
            ],
            CookieAuthenticationDefaults.AuthenticationScheme);

        await audit.RecordAsync(
            "auth.login",
            user.UserName,
            "user",
            user.UserName,
            user.Role.ToString(),
            SourceIp(context),
            cancellationToken);

        await context.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = false });

        return Results.Ok(new UserDto(user.UserName, user.DisplayName, user.Role.ToString()));
    }

    // 不在 Cookie 中放可直接用于校验密码的哈希。改密时随机盐会变化，旧票据随之失效。
    private static string VersionOf(UserAccount user) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user.PasswordHash)));

    /// <summary>每次认证时检查账号状态、角色和密码版本，旧会话不再续期。</summary>
    public static async Task ValidateSessionAsync(CookieValidatePrincipalContext context)
    {
        ClaimsPrincipal? principal = context.Principal;
        string? name = principal?.Identity?.Name;
        if (principal is not null && !string.IsNullOrEmpty(name))
        {
            AccountService accounts = context.HttpContext.RequestServices.GetRequiredService<AccountService>();
            UserAccount? account = await accounts.FindAsync(name, context.HttpContext.RequestAborted);
            if (account is { IsActive: true } && principal.IsInRole(account.Role.ToString())
                && principal.FindFirst(SessionVersion)?.Value == VersionOf(account))
            {
                return;
            }
        }

        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }

    private static async Task<IResult> ChangePasswordAsync(
        HttpContext context,
        AccountService accounts,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? userName = context.User.Identity?.Name;
        if (string.IsNullOrEmpty(userName))
        {
            return Results.Unauthorized();
        }

        PasswordChange? request = await context.Request.ReadFromJsonAsync<PasswordChange>(cancellationToken);
        if (request is null || string.IsNullOrWhiteSpace(request.CurrentPassword)
            || string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Length < 12
            || request.CurrentPassword == request.NewPassword)
        {
            return Results.BadRequest("需要当前密码和至少 12 个字符的不同新密码。");
        }

        await using IDbContextTransaction transaction = await audit.BeginTransactionAsync(cancellationToken);
        if (!await accounts.ChangePasswordAsync(userName, request.CurrentPassword, request.NewPassword, cancellationToken))
        {
            return Results.BadRequest("当前密码验证失败或账号已变更。");
        }

        await audit.RecordAsync("auth.password.changed", userName, "user", userName, null, SourceIp(context), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Results.NoContent();
    }

    // 返回 Task 而不是 Task<IResult>：只有一个 HttpContext 参数的方法会被当成
    // RequestDelegate 绑定，返回值会被丢弃。
    private static async Task LogoutAsync(HttpContext context)
    {
        await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        context.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    private static IResult GetMe(HttpContext context)
    {
        var user = context.User.Identity?.Name;
        if (string.IsNullOrEmpty(user))
        {
            return Results.Unauthorized();
        }

        var role = context.User.FindFirst(ClaimTypes.Role)?.Value ?? UserRole.Student.ToString();
        string displayName = context.User.FindFirst(ClaimTypes.GivenName)?.Value ?? user;
        return Results.Ok(new UserDto(user, displayName, role));
    }

    /// <summary>审计记录。按时间倒序，管理员才能看。</summary>
    private static async Task<IResult> ListAudit(AuditService audit, CancellationToken cancellationToken)
    {
        var entries = await audit.ListAsync(200, cancellationToken);
        var result = entries
            .Select(entry => new AuditEntryDto(
                new DateTimeOffset(DateTime.SpecifyKind(entry.OccurredAt, DateTimeKind.Utc)),
                entry.UserId,
                entry.Action,
                entry.TargetType,
                entry.TargetId,
                entry.Detail,
                entry.IpAddress))
            .ToList();

        return Results.Ok(result);
    }

    private static async Task<IResult> ListUsers(AccountService accounts, CancellationToken cancellationToken)
    {
        var users = await accounts.ListAsync(cancellationToken);
        var result = users
            .Select(user => new UserDto(user.UserName, user.DisplayName, user.Role.ToString()))
            .ToList();

        return Results.Ok(result);
    }

    /// <summary>
    /// 批量导入账号。请求体是 CSV，首行表头：
    /// <c>用户名,显示名,初始密码,角色</c>。角色取 admin / teacher / student。
    /// </summary>
    private static async Task<IResult> ImportUsers(
        HttpContext context,
        AccountService accounts,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(context.Request.Body);
        var csv = await reader.ReadToEndAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(csv))
        {
            return Results.BadRequest("请求体不能为空");
        }

        (List<AccountImportRow> rows, int failed) = ParseCsv(csv);
        if (rows.Count == 0 && failed == 0)
        {
            return Results.BadRequest("没有可导入的数据行");
        }

        UserRole actor = context.User.IsInRole(nameof(UserRole.Admin)) ? UserRole.Admin
            : context.User.IsInRole(nameof(UserRole.Teacher)) ? UserRole.Teacher : UserRole.Student;
        if (actor == UserRole.Student)
        {
            return Results.Forbid();
        }

        await using IDbContextTransaction transaction = await audit.BeginTransactionAsync(cancellationToken);
        ImportResult result = await accounts.ImportAsync(rows, actor, cancellationToken);
        result = result with { Failed = failed + result.Failed };

        await audit.RecordAsync(
            "user.import",
            context.User.Identity?.Name,
            "user",
            string.Empty,
            $"新建 {result.Created}，跳过 {result.Skipped}，失败 {result.Failed}",
            SourceIp(context),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return Results.Ok(result);
    }

    /// <summary>来源 IP。</summary>
    /// <summary>
    /// 审计里的来源 IP 只取宿主解析到的远端地址，不采信客户端自带的转发头——
    /// 否则任何人都能在审计记录里伪造来源。反向代理场景下记录的是代理地址。
    /// </summary>
    private static string SourceIp(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? string.Empty;

    /// <summary>按逻辑记录解析 CSV，含逗号或转义双引号的字段不能错列。保留密码的原始空格。</summary>
    private static (List<AccountImportRow> Rows, int Failed) ParseCsv(string csv)
    {
        using TextFieldParser parser = new(new StringReader(csv))
        {
            CommentTokens = ["#"],
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = false,
        };
        parser.SetDelimiters(",");
        List<AccountImportRow> rows = [];
        int failed = 0;
        bool first = true;

        while (!parser.EndOfData)
        {
            string[]? fields;
            try
            {
                fields = parser.ReadFields();
            }
            catch (MalformedLineException)
            {
                first = false;
                failed++;
                continue;
            }

            if (fields is null)
            {
                break;
            }

            bool isHeader = first && fields.Select(field => field.Trim())
                .SequenceEqual(["用户名", "显示名", "初始密码", "角色"]);
            first = false;
            if (isHeader)
            {
                continue;
            }

            if (fields.Length != 4 || !Enum.GetNames<UserRole>().Contains(fields[3].Trim(), StringComparer.OrdinalIgnoreCase))
            {
                failed++;
                continue;
            }

            UserRole role = Enum.Parse<UserRole>(fields[3].Trim(), true);
            // 用户名与口令去掉首尾空白：CSV 里多打一个空格就会登不进去。
            // 显示名保留原样（可以有内部空格）。
            rows.Add(new AccountImportRow(fields[0].Trim(), fields[1], fields[2].Trim(), role));
        }

        return (rows, failed);
    }
}
