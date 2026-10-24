namespace Galaxy.Core;

public class GalaxyConfig
{
    public string JwtSecret { get; set; } = "galaxy-default-secret-change-me";
    public int JwtExpireHours { get; set; } = 72;
    public string DatabasePath { get; set; } = "galaxy.db";
    public string AdminUsername { get; set; } = "admin";
    public string AdminPassword { get; set; } = "admin123";

    /// <summary>覆盖响应头 Content-Security-Policy；留空使用内置默认值。</summary>
    public string? ContentSecurityPolicy { get; set; }

    /// <summary>允许的跨域来源；留空则同源 + 无凭据严格策略。</summary>
    public string[]? AllowedOrigins { get; set; }

    /// <summary>敏感端点每分钟请求上限（登录/注册/验证码/OAuth）。0 表示禁用限速。</summary>
    public int RateLimitPerMinute { get; set; } = 30;
}
