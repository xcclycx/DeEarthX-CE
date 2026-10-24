using System.Text.Json;
using DeEarthX.Core.Abstractions;

namespace DeEarthX.Web.Ai;

/// <summary>AI 模式的用户配置（持久化到应用数据目录 ai-config.json）。</summary>
public sealed class AiConfig
{
    /// <summary>是否启用 AI 模式。</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// 模型来源：
    /// <c>free</c>     —— 默认。Kilo AI 公共网关的免密免费池（无需账号、无需 Key）。
    /// <c>opencode</c> —— OpenCode Zen 免密车道（上游当前对非官方客户端返回 403，保留备选）。
    /// <c>custom</c>   —— 用户自填 OpenAI 兼容端点（BaseUrl + ApiKey + Model）。
    /// </summary>
    public string Provider { get; set; } = AiProviders.Free;

    /// <summary>自定义提供商的 Base URL（不含 /chat/completions）。</summary>
    public string? BaseUrl { get; set; }

    /// <summary>自定义提供商的 API Key。</summary>
    public string? ApiKey { get; set; }

    /// <summary>模型 id；为空时使用该来源的默认模型。</summary>
    public string? Model { get; set; }

    /// <summary>服务端报错后是否自动提示「可用 AI 模式检查并优化」。</summary>
    public bool AutoSuggest { get; set; } = true;

    /// <summary>单轮对话最多执行多少个工具步骤（防止模型死循环）。</summary>
    public int MaxRounds { get; set; } = 6;

    /// <summary>请求超时（秒）。</summary>
    public int TimeoutSeconds { get; set; } = 120;
}

public static class AiProviders
{
    public const string Free = "free";
    public const string OpenCode = "opencode";
    public const string Custom = "custom";

    public const string FreeBaseUrl = "https://api.kilo.ai/api/gateway";
    public const string FreeDefaultModel = "kilo-auto/free";

    public const string OpenCodeBaseUrl = "https://opencode.ai/inference/v1";
    public const string OpenCodeDefaultModel = "mimo-v2.6-flash-free";

    public static string Normalize(string? provider) =>
        provider is Free or OpenCode or Custom ? provider : Free;

    public static string BaseUrlFor(AiConfig config) => Normalize(config.Provider) switch
    {
        Free => FreeBaseUrl,
        OpenCode => OpenCodeBaseUrl,
        _ => (string.IsNullOrWhiteSpace(config.BaseUrl) ? FreeBaseUrl : config.BaseUrl!.Trim()).TrimEnd('/'),
    };

    public static string ModelFor(AiConfig config) => Normalize(config.Provider) switch
    {
        Free => string.IsNullOrWhiteSpace(config.Model) ? FreeDefaultModel : config.Model!.Trim(),
        OpenCode => string.IsNullOrWhiteSpace(config.Model) ? OpenCodeDefaultModel : config.Model!.Trim(),
        _ => string.IsNullOrWhiteSpace(config.Model) ? FreeDefaultModel : config.Model!.Trim(),
    };

    public static string ApiKeyFor(AiConfig config) => Normalize(config.Provider) switch
    {
        Free => string.Empty,      // Kilo 免费池**不能**带 Authorization，否则 401 INVALID_TOKEN
        OpenCode => "public",      // OpenCode 免密车道的公共凭据
        _ => config.ApiKey ?? string.Empty,
    };
}


/// <summary>
/// 自定义 OpenAI 兼容端点的预设清单（取自 dsh-our-free-model 模板「聚合渠道 / 白嫖方案」里
/// 列出的提供商，只保留支持 OpenAI 兼容协议、且有免费额度或本机免账号的条目）。
/// 选一个预设即可自动填好 BaseUrl，再填自己的 Key（Ollama / LM Studio 不需要 Key）。
/// </summary>
public sealed record AiProviderPreset(
    string Id,
    string Name,
    string BaseUrl,
    bool NeedsKey,
    string? DefaultModel = null,
    string? Note = null);

public static class AiPresets
{
    public static readonly IReadOnlyList<AiProviderPreset> All = new List<AiProviderPreset>
    {
        new("ollama", "Ollama（本机，免 Key）", "http://localhost:11434/v1", false, null, "本机已装 Ollama 时直接可用"),
        new("lmstudio", "LM Studio（本机，免 Key）", "http://localhost:1234/v1", false, null, "本机启动 LM Studio 本地服务器后可用"),
        new("nvidia", "NVIDIA NIM", "https://integrate.api.nvidia.com/v1", true, null, "免费额度充足"),
        new("openrouter", "OpenRouter", "https://openrouter.ai/api/v1", true, null, "含大量 :free 模型"),
        new("groq", "Groq", "https://api.groq.com/openai/v1", true, null, "免费额度 + 极低延迟"),
        new("cerebras", "Cerebras", "https://api.cerebras.ai/v1", true, null, "免费额度"),
        new("gemini", "Google Gemini（OpenAI 兼容）", "https://generativelanguage.googleapis.com/v1beta/openai", true, null, "有免费额度"),
        new("deepseek", "DeepSeek", "https://api.deepseek.com/v1", true),
        new("mistral", "Mistral", "https://api.mistral.ai/v1", true),
        new("siliconflow", "SiliconFlow 硅基流动", "https://api.siliconflow.cn/v1", true, null, "含免费模型"),
        new("zai", "Z.ai（智谱）", "https://api.z.ai/api/paas/v4", true),
        new("kimi", "Kimi / Moonshot", "https://api.moonshot.cn/v1", true),
        new("minimax", "MiniMax", "https://api.minimax.chat/v1", true),
        new("qwen", "通义千问 DashScope", "https://dashscope.aliyuncs.com/compatible-mode/v1", true),
        new("together", "Together AI", "https://api.together.xyz/v1", true),
        new("fireworks", "Fireworks AI", "https://api.fireworks.ai/inference/v1", true),
        new("nebius", "Nebius AI Studio", "https://api.studio.nebius.ai/v1", true),
        new("chutes", "Chutes", "https://llm.chutes.ai/v1", true),
        new("huggingface", "Hugging Face Router", "https://router.huggingface.co/v1", true),
        new("cloudflare", "Cloudflare Workers AI", "https://api.cloudflare.com/client/v4/accounts", true, null, "需把 account id 拼进 BaseUrl"),
    };
}

/// <summary>读写 ai-config.json；GET 接口返回时对 Key 做掩码。</summary>
public sealed class AiConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly IAppDirectoryProvider _dirs;
    private readonly ILogService _log;
    private readonly object _gate = new();

    public AiConfigStore(IAppDirectoryProvider dirs, ILogService log)
    {
        _dirs = dirs;
        _log = log;
    }

    private string FilePath => Path.Combine(_dirs.GetAppDirectory(), "ai-config.json");

    public AiConfig Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(FilePath)) return new AiConfig();
                var json = File.ReadAllText(FilePath);
                return JsonSerializer.Deserialize<AiConfig>(json, JsonOptions) ?? new AiConfig();
            }
            catch (Exception ex)
            {
                _log.Error("读取 AI 配置失败，使用默认值", ex);
                return new AiConfig();
            }
        }
    }

    public void Save(AiConfig config)
    {
        lock (_gate)
        {
            try
            {
                var dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(config, JsonOptions));
            }
            catch (Exception ex)
            {
                _log.Error("保存 AI 配置失败", ex);
                throw;
            }
        }
    }

    /// <summary>返回给前端的视图：隐藏 API Key 明文，只回显是否已配置与指纹。</summary>
    public object ToView(AiConfig config) => new
    {
        enabled = config.Enabled,
        provider = AiProviders.Normalize(config.Provider),
        baseUrl = config.BaseUrl ?? string.Empty,
        model = config.Model ?? string.Empty,
        autoSuggest = config.AutoSuggest,
        maxRounds = config.MaxRounds,
        timeoutSeconds = config.TimeoutSeconds,
        hasApiKey = !string.IsNullOrWhiteSpace(config.ApiKey),
        apiKeyHint = MaskKey(config.ApiKey),
        effectiveBaseUrl = AiProviders.BaseUrlFor(config),
        effectiveModel = AiProviders.ModelFor(config),
    };

    private static string MaskKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return string.Empty;
        var k = key.Trim();
        return k.Length <= 6 ? "****" : $"****{k[^4..]}";
    }
}
