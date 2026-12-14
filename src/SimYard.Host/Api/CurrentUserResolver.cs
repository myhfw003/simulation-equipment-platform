namespace SimYard.Host.Api;

/// <summary>所有环境只使用认证中间件验证后的身份。</summary>
internal static class CurrentUserResolver
{
    public static string? Resolve(HttpContext context) =>
        context.User.Identity is { IsAuthenticated: true, Name: { Length: > 0 } name } ? name : null;
}
