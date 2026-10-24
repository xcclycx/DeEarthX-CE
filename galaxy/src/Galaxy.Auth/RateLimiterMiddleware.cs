using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;

namespace Galaxy.Auth;

/// <summary>
/// 轻量进程内固定窗口限速（无外部依赖，适合单实例部署）。
/// <para>
/// 主要目标：登录 / 注册 / 验证码 / OAuth token 等敏感端点防止暴力枚举与滥用。
/// 键为 <c>客户端IP + 路由前缀</c>。多实例部署时应替换为分布式限速（如 Redis），
/// 此处保留单机基线防护。
/// </para>
/// </summary>
public sealed class RateLimiterMiddleware
{
    private sealed record Window(int Count, long ResetAt);

    private readonly RequestDelegate _next;
    private readonly int _maxRequests;
    private readonly TimeSpan _window;
    private readonly ConcurrentDictionary<string, Window> _buckets = new(StringComparer.Ordinal);
    private readonly string[] _protectedPrefixes =
    {
        "/api/auth/login",
        "/api/auth/register",
        "/api/auth/send-verify-code",
        "/api/oauth2/token",
        "/api/oauth2/authorize",
    };

    public RateLimiterMiddleware(RequestDelegate next, int maxRequests, TimeSpan window)
    {
        _next = next;
        _maxRequests = maxRequests;
        _window = window;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "";
        var prefix = MatchPrefix(path);

        // 非敏感路径不参与限速。
        if (prefix is null)
        {
            await _next(context);
            return;
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var key = $"{ip}|{prefix}";

        var count = Increment(key, now);

        if (count > _maxRequests)
        {
            context.Response.StatusCode = 429;
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.Headers["Retry-After"] = "60";
            await context.Response.WriteAsync(
                System.Text.Json.JsonSerializer.Serialize(new { status = 429, message = "请求过于频繁，请稍后重试" }));
            return;
        }

        await _next(context);
    }

    private string? MatchPrefix(string path)
    {
        foreach (var prefix in _protectedPrefixes)
        {
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return prefix;
            }
        }
        return null;
    }

    /// <summary>原子递增窗口计数并返回最新值。</summary>
    private int Increment(string key, long now)
    {
        var windowMs = (long)_window.TotalMilliseconds;
        while (true)
        {
            if (!_buckets.TryGetValue(key, out var existing))
            {
                var seed = new Window(1, now + windowMs);
                if (_buckets.TryAdd(key, seed)) return seed.Count;
                continue;
            }

            if (now >= existing.ResetAt)
            {
                var fresh = new Window(1, now + windowMs);
                if (_buckets.TryUpdate(key, fresh, existing)) return fresh.Count;
                continue;
            }

            var next = new Window(existing.Count + 1, existing.ResetAt);
            if (_buckets.TryUpdate(key, next, existing)) return next.Count;
        }
    }
}