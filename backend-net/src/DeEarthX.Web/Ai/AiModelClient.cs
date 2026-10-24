using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeEarthX.Core.Abstractions;

namespace DeEarthX.Web.Ai;

/// <summary>对话的一条消息（OpenAI Chat Completions 形状）。</summary>
public sealed record AiChatMessage(string Role, string Content);

/// <summary>模型清单条目。</summary>
public sealed record AiModelInfo(string Id, string Display, bool Free);

/// <summary>
/// OpenAI 兼容的模型调用客户端。三条车道共用同一套请求形状：
/// <list type="bullet">
///   <item><c>free</c>：Kilo 公共网关免费池，免 Key、免登录，直接 POST。</item>
///   <item><c>opencode</c>：OpenCode Zen 免密车道，需要整套客户端指纹头与会话 id。</item>
///   <item><c>custom</c>：用户自填 BaseUrl / ApiKey。</item>
/// </list>
/// 说明：OpenCode 车道按模板 <c>src/upstream.js</c> 的 v2 指纹实现（UA、四个同值会话头、
/// 不带 v1 专用头）。上游 2026-10-24 起对非官方客户端统一返回 403 FreeTierError，
/// 因此默认车道为 Kilo；该车道保留以便上游放开后直接可用。
/// </summary>
public sealed class AiModelClient
{
    private const string Base62 = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    private const string OpenCodeClientUa = "opencode/latest/2.0.26/cli";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly ILogService _log;
    private readonly HttpClient _http;

    public AiModelClient(ILogService log)
    {
        _log = log;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(180) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("DeEarthX-AiMode/1.0");
    }

    // ────────────────────────────────────────────────────────────── 模型清单

    public async Task<List<AiModelInfo>> ListModelsAsync(AiConfig config, CancellationToken ct)
    {
        var provider = AiProviders.Normalize(config.Provider);
        var baseUrl = AiProviders.BaseUrlFor(config);
        var url = $"{baseUrl}/models";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        ApplyAuth(request, config, provider);

        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"获取模型列表失败 HTTP {(int)response.StatusCode}: {Truncate(text, 300)}");
        }

        var root = JsonNode.Parse(text);
        var rows = root?["data"]?.AsArray() ?? root?["models"]?.AsArray() ?? root?.AsArray();
        var result = new List<AiModelInfo>();

        if (rows is not null)
        {
            foreach (var row in rows)
            {
                string? id = row is JsonValue v ? v.GetValue<string>() : row?["id"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(id)) continue;

                // Kilo 用 isFree 标记免费池；其余车道全部视为可用（上游会自己拒绝付费 id）。
                bool free = row?["isFree"]?.GetValue<bool>() ?? provider != AiProviders.Free;
                if (provider == AiProviders.Free && !free) continue;

                var display = row?["name"]?.GetValue<string>() ?? id!;
                result.Add(new AiModelInfo(id!, display, free));
            }
        }

        // 免费车道默认模型排序靠前，便于「默认免费模型」直接选中。
        var defaultModel = AiProviders.ModelFor(config);
        return result
            .OrderByDescending(m => m.Id == defaultModel)
            .ThenBy(m => m.Id, StringComparer.Ordinal)
            .ToList();
    }

    // ────────────────────────────────────────────────────────────── 对话

    /// <summary>发一轮对话，返回助手回复文本。</summary>
    public async Task<string> ChatAsync(
        AiConfig config,
        IReadOnlyList<AiChatMessage> messages,
        CancellationToken ct)
    {
        var provider = AiProviders.Normalize(config.Provider);
        var baseUrl = AiProviders.BaseUrlFor(config);
        var model = AiProviders.ModelFor(config);
        var url = $"{baseUrl}/chat/completions";

        var body = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["messages"] = messages.Select(m => new { role = m.Role, content = m.Content }).ToArray(),
            ["stream"] = false,
            ["temperature"] = 0.2,
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        ApplyAuth(request, config, provider);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(config.TimeoutSeconds, 10, 600)));

        using var response = await _http.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var hint = (int)response.StatusCode == 403
                ? "（该车道可能已被上游限制，建议切换到默认 free 车道或配置自定义 API）"
                : string.Empty;
            throw new InvalidOperationException($"模型调用失败 HTTP {(int)response.StatusCode}{hint}: {Truncate(text, 400)}");
        }

        var root = JsonNode.Parse(text);
        var content = root?["choices"]?[0]?["message"]?["content"];

        if (content is JsonValue cv)
        {
            return cv.GetValue<string>() ?? string.Empty;
        }

        // 少数网关把 content 返回成分段数组。
        if (content is JsonArray arr)
        {
            var sb = new StringBuilder();
            foreach (var part in arr)
            {
                var t = part?["text"]?.GetValue<string>();
                if (!string.IsNullOrEmpty(t)) sb.Append(t);
            }
            return sb.ToString();
        }

        _log.Debug($"模型返回无 content: {Truncate(text, 300)}");
        return string.Empty;
    }

    // ────────────────────────────────────────────────────────────── 内部

    private void ApplyAuth(HttpRequestMessage request, AiConfig config, string provider)
    {
        var apiKey = AiProviders.ApiKeyFor(config);
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.TryAddWithoutValidation("authorization", $"Bearer {apiKey}");
        }

        if (provider != AiProviders.OpenCode) return;

        // OpenCode v2 客户端指纹：UA + 四个同值会话头，且不带 x-opencode-request。
        var session = MintOpenCodeSession();
        request.Headers.TryAddWithoutValidation("user-agent", OpenCodeClientUa);
        request.Headers.TryAddWithoutValidation("x-opencode-client", "cli");
        request.Headers.TryAddWithoutValidation("x-opencode-project", "global");
        request.Headers.TryAddWithoutValidation("x-opencode-session", session);
        request.Headers.TryAddWithoutValidation("x-opencode-session-id", session);
        request.Headers.TryAddWithoutValidation("x-session-affinity", session);
        request.Headers.TryAddWithoutValidation("x-session-id", session);
    }

    /// <summary>
    /// 按模板 <c>src/upstream.js</c> 铸造上游接受的会话 id：
    /// <c>ses_</c> + 48 位 <c>~(ts_ms*0x1000 + counter)</c> 的 12 位十六进制 + 14 位 base62。
    /// </summary>
    private static string MintOpenCodeSession()
    {
        var timestamp = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var value = ~(timestamp * 0x1000UL + 1UL) & 0xFFFFFFFFFFFFUL;
        var hex = value.ToString("x16")[^12..];

        var suffix = new char[14];
        Span<byte> random = stackalloc byte[14];
        Random.Shared.NextBytes(random);
        for (var i = 0; i < 14; i++) suffix[i] = Base62[random[i] % 62];

        return $"ses_{hex}{new string(suffix)}";
    }

    private static string Truncate(string text, int max) =>
        string.IsNullOrEmpty(text) ? string.Empty : text.Length <= max ? text : text[..max] + "…";
}
