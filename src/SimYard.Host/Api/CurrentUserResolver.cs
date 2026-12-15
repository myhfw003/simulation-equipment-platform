using System.Security.Claims;
using SimYard.Storage;

namespace SimYard.Host.Api;

/// <summary>所有环境只使用认证中间件验证后的身份。</summary>
internal static class CurrentUserResolver
{
    public static string? Resolve(HttpContext context) =>
        context.User.Identity is { IsAuthenticated: true, Name: { Length: > 0 } name } ? name : null;

    /// <summary>取当前用户的角色。无法解析时返回 null，按无权限处理。</summary>
    public static UserRole? Role(HttpContext context) =>
        Enum.TryParse(context.User.FindFirstValue(ClaimTypes.Role), out UserRole role) ? role : null;
}
