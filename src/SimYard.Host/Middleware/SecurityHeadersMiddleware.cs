namespace SimYard.Host.Middleware;

/// <summary>
/// 给每个响应补上常见安全响应头。
/// </summary>
/// <remarks>
/// <para>
/// 控制台是内网自用的 Web 应用，但同一套服务会经 Nginx 对学生机开放，
/// 补上这些头能挡掉最常见的低成本攻击面：MIME 嗅探、点击劫持、跨站脚本外泄。
/// </para>
/// <para>
/// 内容安全策略按当前前端实际用法定：脚本全部是打包产物（<c>script-src 'self'</c>）；
/// 样式有大量 React 内联 style 属性，需要 <c>'unsafe-inline'</c>；
/// 实时通道走 WebSocket，<c>connect-src</c> 允许 <c>ws:</c> 与 <c>wss:</c>。
/// 前端若引入内联脚本或外部资源，这里要同步放宽。
/// </para>
/// </remarks>
public static class SecurityHeadersMiddleware
{
    /// <summary>内容安全策略。</summary>
    public const string ContentSecurityPolicy =
        "default-src 'self'; "
        + "script-src 'self'; "
        + "style-src 'self' 'unsafe-inline'; "
        + "img-src 'self' data:; "
        + "font-src 'self' data:; "
        + "connect-src 'self' ws: wss:; "
        + "object-src 'none'; "
        + "base-uri 'self'; "
        + "form-action 'self'; "
        + "frame-ancestors 'none'";

    /// <summary>挂上安全响应头中间件。</summary>
    /// <param name="app">应用管道。</param>
    public static void UseSecurityHeaders(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                IHeaderDictionary headers = context.Response.Headers;
                headers["X-Content-Type-Options"] = "nosniff";
                headers["X-Frame-Options"] = "DENY";
                headers["Referrer-Policy"] = "no-referrer";
                headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
                headers["Content-Security-Policy"] = ContentSecurityPolicy;
                return Task.CompletedTask;
            });

            await next(context);
        });
    }
}
