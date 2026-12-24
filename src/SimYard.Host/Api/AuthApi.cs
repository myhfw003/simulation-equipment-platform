using System.Globalization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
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
        // 开发演示账号：仅在 Demo:Enabled=true 时返回清单，正式上线不配置即空。
        group.MapGet("/auth/demo-accounts", (IConfiguration configuration) => Results.Ok(DemoAccounts.ToDto(configuration)));
        // .NET 10 没有 RequireRole 端点扩展，用 AuthorizeAttribute 指定角色。
        group.MapGet("/admin/audit", ListAudit)
            .RequireAuthorization(new AuthorizeAttribute { Roles = nameof(UserRole.Admin) });
        // 节点信息：多节点部署时每个节点自报身份与容量，供反向代理路由与运维核对。
        group.MapGet("/cluster/node", GetNodeInfo);
        // 容量实验指标：只读，管理员可看；读取即清零窗口（两次调用之间的增量）。
        group.MapGet("/admin/metrics", GetMetrics)
            .RequireAuthorization(new AuthorizeAttribute { Roles = nameof(UserRole.Admin) });
        group.MapGet("/admin/users", ListUsers)
            .RequireAuthorization(new AuthorizeAttribute { Roles = UserRole.Admin.ToString() });
        // 新建单个账号：控制台的「新建账号」表单走这里，批量导入另走 import。
        group.MapPost("/admin/users", CreateUser)
            .RequireAuthorization(new AuthorizeAttribute { Roles = UserRole.Admin.ToString() });
        // 停用、启用与重置口令：管理员对账号的处置动作，都记审计。
        group.MapPost("/admin/users/{userName}/disable", DisableUser)
            .RequireAuthorization(new AuthorizeAttribute { Roles = nameof(UserRole.Admin) });
        group.MapPost("/admin/users/{userName}/enable", EnableUser)
            .RequireAuthorization(new AuthorizeAttribute { Roles = nameof(UserRole.Admin) });
        group.MapPost("/admin/users/{userName}/reset-password", ResetUserPassword)
            .RequireAuthorization(new AuthorizeAttribute { Roles = nameof(UserRole.Admin) });
        // 单独配额：覆盖全局 Runs:MaxPerUser，0 不限，null 恢复默认。
        group.MapPost("/admin/users/{userName}/run-quota", SetUserRunQuota)
            .RequireAuthorization(new AuthorizeAttribute { Roles = nameof(UserRole.Admin) });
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
        LoginThrottle throttle,
        CancellationToken cancellationToken)
    {
        var request = await context.Request.ReadFromJsonAsync<LoginRequest>(cancellationToken);

        if (request is null || string.IsNullOrWhiteSpace(request.UserName))
        {
            return Results.BadRequest();
        }

        string sourceIp = SourceIp(context);

        // 失败太多次先锁一会儿，别让撞库一直试。锁定期内不再校验口令，也不区分账号是否存在。
        if (throttle.IsLocked(request.UserName, sourceIp))
        {
            int retryAfter = throttle.RetryAfterSeconds(request.UserName, sourceIp);
            context.Response.Headers.RetryAfter = Math.Max(retryAfter, 1).ToString();
            await audit.RecordAsync(
                "auth.login.throttled",
                request.UserName,
                "user",
                request.UserName,
                $"登录失败次数过多，锁定 {retryAfter} 秒",
                sourceIp,
                cancellationToken);

            return Results.Json(
                new { error = "登录失败次数过多，请稍后再试。" },
                statusCode: StatusCodes.Status429TooManyRequests);
        }

        var user = await accounts.ValidateAsync(request.UserName, request.Password ?? string.Empty, cancellationToken);
        if (user is null)
        {
            throttle.RegisterFailure(request.UserName, sourceIp);

            // 账号不存在与密码错误返回同样的结果，不暴露账号是否存在。
            await audit.RecordAsync(
                "auth.login.failed",
                request.UserName,
                "user",
                request.UserName,
                "用户名或密码错误",
                sourceIp,
                cancellationToken);

            return Results.Unauthorized();
        }

        throttle.RegisterSuccess(request.UserName, sourceIp);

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
            sourceIp,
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

    /// <summary>
    /// 审计记录：可按动作、操作者与时间范围过滤，并分页。
    /// </summary>
    /// <remarks>
    /// 动作按前缀匹配：<c>run</c> 命中 <c>run.pause</c> 这类同前缀动作。
    /// 记录里不出现 MQTT 凭据与接线单口令。
    /// </remarks>
    private static IResult GetNodeInfo(
        HttpContext context,
        SimYard.Host.Simulation.RunManager manager,
        SimYard.Host.Simulation.ModbusGateway gateway,
        ClusterOptions cluster)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(new NodeInfoDto(
            manager.NodeId,
            manager.PublicApiUrl,
            manager.ModbusPublicHost,
            manager.MqttPublicHost,
            manager.PublishedCount,
            manager.MaxTotalRuns,
            gateway.PortCount,
            gateway.Capacity,
            gateway.ReservedCount,
            cluster.Peers));
    }

    private static DateTimeOffset _metricsWindowStart = DateTimeOffset.UtcNow;

    private static IResult GetMetrics(
        HttpContext context,
        SimYard.Host.Simulation.RunManager manager,
        SimYard.Host.Simulation.ModbusGateway gateway)
    {
        SimYard.Host.Simulation.SimulationMetricsSnapshot snapshot = SimYard.Host.Simulation.SimulationMetrics.Take();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        double seconds = Math.Max(0.001, (now - _metricsWindowStart).TotalSeconds);
        _metricsWindowStart = now;
        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(new SimYard.Host.Simulation.SimulationMetricsDto(
            now.AddSeconds(-seconds),
            seconds,
            manager.PublishedCount,
            gateway.ListeningPortCount,
            manager.HistoryEstimatedBytes / (1024 * 1024),
            snapshot.Steps,
            snapshot.MeanStepMicroseconds,
            snapshot.StepHistogram,
            snapshot.Wakes,
            snapshot.WakeHistogram,
            snapshot.JitterSamples,
            snapshot.MeanJitterMilliseconds,
            snapshot.JitterHistogram));
    }

    private static async Task<IResult> ListAudit(
        HttpContext context, AuditService audit, CancellationToken cancellationToken)
    {
        string? action = context.Request.Query["action"].FirstOrDefault();
        string? actor = context.Request.Query["actor"].FirstOrDefault();
        if (!TryParseTime(context.Request.Query["from"].FirstOrDefault(), out DateTimeOffset? from)
            || !TryParseTime(context.Request.Query["to"].FirstOrDefault(), out DateTimeOffset? to))
        {
            return Results.BadRequest("时间格式无效，请用 ISO 8601。");
        }

        int limit = ParseNumber(context.Request.Query["limit"].FirstOrDefault(), 50, 1, 500);
        int offset = ParseNumber(context.Request.Query["offset"].FirstOrDefault(), 0, 0, int.MaxValue);

        (IReadOnlyList<AuditEntry> entries, int total) = await audit.QueryAsync(
            action, actor, from, to, limit, offset, cancellationToken);
        var items = entries
            .Select(entry => new AuditEntryDto(
                new DateTimeOffset(DateTime.SpecifyKind(entry.OccurredAt, DateTimeKind.Utc)),
                entry.UserId,
                entry.Action,
                entry.TargetType,
                entry.TargetId,
                entry.Detail,
                entry.IpAddress))
            .ToList();

        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(new AuditPageDto(items, total, limit, offset));
    }

    /// <summary>账号清单：管理员看得到状态、创建时间与来源。</summary>
    private static async Task<IResult> ListUsers(
        HttpContext context, AccountService accounts, CancellationToken cancellationToken)
    {
        var users = await accounts.ListAsync(cancellationToken);
        var result = users
            .Select(user => new AdminUserDto(
                user.UserName, user.DisplayName, user.Role.ToString(), user.IsActive,
                user.CreatedAt.ToUniversalTime(), user.Source, user.RunQuota))
            .ToList();

        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(result);
    }

    /// <summary>
    /// 新建单个账号。控制台的「新建账号」表单走这里，批量名单另走导入接口。
    /// </summary>
    /// <remarks>
    /// 失败要说得让人能改：登录名重复、角色不对、口令太短，各给各的话。
    /// </remarks>
    private static async Task<IResult> CreateUser(
        HttpContext context,
        AccountService accounts,
        AuditService audit,
        CreateUserRequest? request,
        CancellationToken cancellationToken)
    {
        string? admin = CurrentUserResolver.Resolve(context);
        if (admin is null)
        {
            return Results.Unauthorized();
        }

        if (request is null || string.IsNullOrWhiteSpace(request.UserName))
        {
            return Results.BadRequest("请填写登录名。");
        }

        string userName = request.UserName.Trim();
        if (userName.Length > 64)
        {
            return Results.BadRequest("登录名最长 64 个字符。");
        }

        if (request.DisplayName.Trim().Length > 64)
        {
            return Results.BadRequest("显示名最长 64 个字符。");
        }

        if (string.IsNullOrWhiteSpace(request.Password) || request.Password.Length < 12)
        {
            return Results.BadRequest("初始口令至少 12 位。");
        }

        if (!Enum.TryParse(request.Role, ignoreCase: true, out UserRole role)
            || !AccountService.CanImportRole(UserRole.Admin, role))
        {
            return Results.BadRequest("角色只能是 Admin、Teacher 或 Student。");
        }

        try
        {
            if (!await accounts.CreateAsync(
                userName, request.DisplayName, request.Password, role, "手工", cancellationToken))
            {
                return Results.BadRequest($"登录名 {userName} 已存在。");
            }
        }
        catch (DbUpdateException)
        {
            // 唯一索引兜底：大小写不同的同名账号也会撞在这里。
            return Results.BadRequest($"登录名 {userName} 已存在。");
        }

        // 审计里不写口令本身。
        await audit.RecordAsync("account.create", admin, "account", userName, request.DisplayName,
            context.Connection.RemoteIpAddress?.ToString(), cancellationToken);

        UserAccount? user = await accounts.FindAsync(userName, cancellationToken);
        return Results.Created($"/api/admin/users/{userName}", new AdminUserDto(
            userName,
            user?.DisplayName ?? userName,
            role.ToString(),
            true,
            (user?.CreatedAt ?? DateTimeOffset.UtcNow).ToUniversalTime(),
            user?.Source ?? "手工",
            user?.RunQuota));
    }

    /// <summary>停用账号：不能登录，已登录会话在下一次请求时失效。</summary>
    private static async Task<IResult> DisableUser(
        string userName, HttpContext context, AccountService accounts, AuditService audit,
        CancellationToken cancellationToken)
    {
        string? admin = CurrentUserResolver.Resolve(context);
        if (admin is null)
        {
            return Results.Unauthorized();
        }

        if (userName.Equals(admin, StringComparison.Ordinal))
        {
            return Results.BadRequest("不能停用自己的账号。");
        }

        if (!await accounts.SetActiveAsync(userName, false, cancellationToken))
        {
            return Results.NotFound();
        }

        await audit.RecordAsync("account.disable", admin, "account", userName, null,
            context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        return Results.NoContent();
    }

    /// <summary>启用账号。</summary>
    private static async Task<IResult> EnableUser(
        string userName, HttpContext context, AccountService accounts, AuditService audit,
        CancellationToken cancellationToken)
    {
        string? admin = CurrentUserResolver.Resolve(context);
        if (admin is null)
        {
            return Results.Unauthorized();
        }

        if (!await accounts.SetActiveAsync(userName, true, cancellationToken))
        {
            return Results.NotFound();
        }

        await audit.RecordAsync("account.enable", admin, "account", userName, null,
            context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        return Results.NoContent();
    }

    /// <summary>管理员重置口令：旧会话随即失效。</summary>
    private static async Task<IResult> ResetUserPassword(
        string userName,
        HttpContext context,
        AccountService accounts,
        AuditService audit,
        ResetPasswordRequest? request,
        CancellationToken cancellationToken)
    {
        string? admin = CurrentUserResolver.Resolve(context);
        if (admin is null)
        {
            return Results.Unauthorized();
        }

        if (request is null || string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Length < 12)
        {
            return Results.BadRequest("新口令至少 12 位。");
        }

        if (!await accounts.ResetPasswordAsync(userName, request.NewPassword, cancellationToken))
        {
            return Results.NotFound();
        }

        // 审计里不写口令本身。
        await audit.RecordAsync("account.reset-password", admin, "account", userName, null,
            context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        return Results.NoContent();
    }

    /// <summary>管理员为某账号单独设定运行实例上限；null 恢复全局默认，0 不限。</summary>
    private static async Task<IResult> SetUserRunQuota(
        string userName,
        HttpContext context,
        AccountService accounts,
        AuditService audit,
        SetRunQuotaRequest? request,
        CancellationToken cancellationToken)
    {
        string? admin = CurrentUserResolver.Resolve(context);
        if (admin is null)
        {
            return Results.Unauthorized();
        }

        if (request is null || request.MaxRuns is < 0 or > 100000)
        {
            return Results.BadRequest("实例上限应为 0（不限）到 100000 之间的整数，或 null 恢复默认。");
        }

        if (!await accounts.SetRunQuotaAsync(userName, request.MaxRuns, cancellationToken))
        {
            return Results.NotFound();
        }

        await audit.RecordAsync("account.run-quota", admin, "account", userName,
            request.MaxRuns is null ? "恢复默认配额" : $"实例上限 {request.MaxRuns}",
            context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        return Results.NoContent();
    }

    /// <summary>时间参数：空值表示不限，格式不对直接报错，不静默忽略。</summary>
    private static bool TryParseTime(string? raw, out DateTimeOffset? value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = null;
            return true;
        }

        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset parsed))
        {
            value = parsed;
            return true;
        }

        value = null;
        return false;
    }

    private static int ParseNumber(string? raw, int fallback, int min, int max)
    {
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
        {
            return fallback;
        }

        return Math.Clamp(value, min, max);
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
