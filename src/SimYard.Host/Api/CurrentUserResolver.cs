namespace SimYard.Host.Api;

/// <summary>
/// 解析当前请求对应的用户。
/// </summary>
/// <remarks>
/// 正式路径是 Cookie 认证。开发环境额外允许请求头 <c>X-SimYard-User</c>，
/// 方便用 curl 调试；生产环境该请求头一律忽略——否则任何人都能冒充他人。
/// </remarks>
internal static class CurrentUserResolver
{
    /// <summary>开发环境用的身份请求头。</summary>
    public const string HeaderName = "X-SimYard-User";

    /// <summary>取当前用户的登录名。未登录时返回 null。</summary>
    public static string? Resolve(HttpContext context, IHostEnvironment environment)
    {
        var name = context.User.Identity?.Name;
        if (!string.IsNullOrEmpty(context.User.Identity?.IsAuthenticated == true ? name : null))
        {
            return name;
        }

        if (environment.IsDevelopment()
            && context.Request.Headers[HeaderName].FirstOrDefault() is { Length: > 0 } header)
        {
            return header;
        }

        return null;
    }
}
