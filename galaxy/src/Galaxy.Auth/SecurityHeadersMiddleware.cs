using Galaxy.Core;
using Microsoft.AspNetCore.Http;

namespace Galaxy.Auth;

/// <summary>
/// 为所有响应追加基线安全响应头，缓解点击劫持、MIME 嗅探、XSS 等常见 Web 风险。
/// CSP 采用「相对宽松」策略：默认允许本站资源与内联样式（Ant Design 需要内联样式），
/// 生产环境可通过 <c>Galaxy:ContentSecurityPolicy</c> 覆盖为更严格策略。
/// </summary>
public sealed class SecurityHeadersMiddleware
{
    private readonly RequestDelegate _next;
    private readonly string? _csp;

    public SecurityHeadersMiddleware(RequestDelegate next, GalaxyConfig config)
    {
        _next = next;
        _csp = string.IsNullOrWhiteSpace(config.ContentSecurityPolicy)
            ? DefaultCsp
            : config.ContentSecurityPolicy;
    }

    private const string DefaultCsp =
        "default-src 'self'; " +
        "script-src 'self' 'unsafe-inline'; " +
        "style-src 'self' 'unsafe-inline'; " +
        "img-src 'self' data: https:; " +
        "font-src 'self' data:; " +
        "connect-src 'self' https: wss:; " +
        "frame-ancestors 'none'; " +
        "base-uri 'self'; " +
        "form-action 'self'";

    public Task InvokeAsync(HttpContext context)
    {
        var headers = context.Response.Headers;

        // 禁止被 iframe 嵌入（防点击劫持）；与 CSP frame-ancestors 'none' 保持一致，双重保险。
        headers["X-Frame-Options"] = "DENY";

        // 禁止浏览器 MIME 类型嗅探。
        headers["X-Content-Type-Options"] = "nosniff";

        // 限制 referrer 信息泄露。
        headers["Referrer-Policy"] = "strict-origin-when-cross-origin";

        // 禁止旧版浏览器 XSS 过滤导致的行为差异；现代浏览器忽略。
        headers["X-XSS-Protection"] = "0";

        // 跨域资源隔离基线。
        headers["Cross-Origin-Opener-Policy"] = "same-origin";
        headers["Permissions-Policy"] =
            "camera=(), microphone=(), geolocation=(), payment=(), usb=()";

        if (context.Request.IsHttps)
        {
            // 仅 HTTPS 下声明 HSTS，避免本地 HTTP 调试被 HSTS 锁死。
            headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";
        }

        headers["Content-Security-Policy"] = _csp;

        return _next(context);
    }
}