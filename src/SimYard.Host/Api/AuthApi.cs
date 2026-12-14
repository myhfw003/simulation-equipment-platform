using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using SimYard.Host.Contracts;
using SimYard.Storage;

namespace SimYard.Host.Api;

/// <summary>认证与账号管理接口。契约见 <c>docs/02-架构设计.md</c> §7.1。</summary>
public static class AuthApi
{
    /// <summary>把认证相关接口挂到应用上。</summary>
    public static void MapAuthEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api");

        group.MapPost("/auth/login", LoginAsync);
        group.MapPost("/auth/logout", LogoutAsync);
        group.MapGet("/me", GetMe);
        // .NET 10 没有 RequireRole 端点扩展，用 AuthorizeAttribute 指定角色。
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
            return Results.Unauthorized();
        }

        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, user.UserName),
                new Claim(ClaimTypes.Name, user.UserName),
                new Claim(ClaimTypes.Role, user.Role.ToString()),
            ],
            CookieAuthenticationDefaults.AuthenticationScheme);

        await context.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = false });

        return Results.Ok(new UserDto(user.UserName, user.DisplayName, user.Role.ToString()));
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
        return Results.Ok(new UserDto(user, user, role));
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
        CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(context.Request.Body);
        var csv = await reader.ReadToEndAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(csv))
        {
            return Results.BadRequest("请求体不能为空");
        }

        var rows = ParseCsv(csv);
        if (rows.Count == 0)
        {
            return Results.BadRequest("没有可导入的数据行");
        }

        var result = await accounts.ImportAsync(rows, cancellationToken);
        return Results.Ok(result);
    }

    /// <summary>解析 CSV。用的是朴素的按逗号切分，不支持带引号的字段。</summary>
    private static List<AccountImportRow> ParseCsv(string csv)
    {
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var rows = new List<AccountImportRow>();

        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            if (line.StartsWith('#'))
            {
                continue;
            }

            // 跳过表头。
            if (index == 0 && line.Contains("用户名", StringComparison.Ordinal))
            {
                continue;
            }

            var fields = line.Split(',').Select(field => field.Trim().Trim('"')).ToArray();
            if (fields.Length < 3)
            {
                continue;
            }

            var role = fields.Length >= 4 && Enum.TryParse<UserRole>(fields[3], true, out var parsed)
                ? parsed
                : UserRole.Student;

            rows.Add(new AccountImportRow(fields[0], fields[1], fields[2], role));
        }

        return rows;
    }
}
