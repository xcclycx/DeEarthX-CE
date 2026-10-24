using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeEarthX.Core.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace DeEarthX.Web.Ai;

/// <summary>
/// 本软件的「OpenAI 兼容端点」，供内嵌 DSH 直接作为模型后端使用。
///
/// 这样 DSH 用的就是**本软件当前已有的免费模型配置**（默认 Kilo 免密免费池，
/// 用户若配了自定义 API 也自动沿用），不需要 DSH 再单独登录或填 Key。
///
/// 提供：
///   GET  /ai/v1/models             OpenAI 兼容模型清单
///   POST /ai/v1/chat/completions    OpenAI 兼容对话（支持 stream / tool calls 透传）
/// </summary>
public static class AiProxyRoutes
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static HttpClient CreateHttp(AiConfig config)
    {
        var http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(Math.Clamp(config.TimeoutSeconds, 10, 600)),
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DeEarthX-DSH-Bridge/1.0");
        return http;
    }

    public static void MapAiProxyRoutes(this WebApplication app, JsonSerializerOptions jsonOpts)
    {
        // ───────────────────────────── 模型清单

        app.MapGet("/ai/v1/models", async (AiConfigStore store, AiModelClient client, CancellationToken ct) =>
        {
            var config = store.Load();
            var items = new List<object>();

            try
            {
                var models = await client.ListModelsAsync(config, ct);
                items.AddRange(models.Select(m => (object)new
                {
                    id = m.Id,
                    @object = "model",
                    owned_by = "deearthx",
                    name = m.Display,
                }));
            }
            catch (Exception ex)
            {
                // 拉取失败时至少保证默认模型可用（DSH 启动不应因此中断）。
                app.Logger.LogDebug(ex, "为 DSH 拉取模型清单失败，回退到默认模型");
            }

            var defaultModel = AiProviders.ModelFor(config);
            if (items.Count == 0 || !items.Any(o => o.ToString()?.Contains(defaultModel) == true))
            {
                items.Insert(0, new { id = defaultModel, @object = "model", owned_by = "deearthx", name = "默认免费模型" });
            }

            return Results.Json(new { @object = "list", data = items }, jsonOpts);
        });

        // ───────────────────────────── 对话（透传，含流式与工具调用）

        app.MapPost("/ai/v1/chat/completions", async (HttpContext ctx, AiConfigStore store, ILogService log, CancellationToken ct) =>
        {
            var config = store.Load();
            var provider = AiProviders.Normalize(config.Provider);
            var baseUrl = AiProviders.BaseUrlFor(config);

            string bodyText;
            using (var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8))
            {
                bodyText = await reader.ReadToEndAsync(ct);
            }

            if (string.IsNullOrWhiteSpace(bodyText))
            {
                ctx.Response.StatusCode = 400;
                await ctx.Response.WriteAsJsonAsync(new { error = new { message = "缺少请求体" } }, ct);
                return;
            }

            JsonNode? body;
            try
            {
                body = JsonNode.Parse(bodyText);
            }
            catch (Exception ex)
            {
                ctx.Response.StatusCode = 400;
                await ctx.Response.WriteAsJsonAsync(new { error = new { message = $"无效的 JSON: {ex.Message}" } }, ct);
                return;
            }

            if (body is not JsonObject obj)
            {
                ctx.Response.StatusCode = 400;
                await ctx.Response.WriteAsJsonAsync(new { error = new { message = "请求体必须是 JSON 对象" } }, ct);
                return;
            }

            // DSH 传入的模型名若不在当前配置里（例如用户切换了自定义 API），
            // 统一回落到本软件当前生效的模型，保证一定能跑。
            var requestedModel = obj["model"]?.GetValue<string>();
            var effectiveModel = AiProviders.ModelFor(config);
            if (!string.IsNullOrWhiteSpace(requestedModel) &&
                !string.Equals(requestedModel, effectiveModel, StringComparison.OrdinalIgnoreCase))
            {
                log.Debug($"DSH 请求模型 {requestedModel}，回落到本软件当前模型 {effectiveModel}");
            }
            obj["model"] = effectiveModel;

            var wantsStream = obj["stream"]?.GetValue<bool>() ?? false;

            // 关键：上游免费池（Kilo）不支持 stream=true，一律非流式请求，
            // 需要流式时由本端点把完整结果合成为标准 SSE 增量。
            obj["stream"] = false;

            log.Debug($"DSH 桥接请求：provider={provider}, base={baseUrl}, body={obj.ToJsonString()}");

            using var http = CreateHttp(config);
            // 免费池里的模型可用性会波动（例如 kilo-auto/free 的自动路由偶尔 503），
            // 因此按优先级自动降级，保证 DSH 侧始终有答复。
            var candidates = new List<string>();
            var primary = effectiveModel;
            if (!string.IsNullOrWhiteSpace(requestedModel)) candidates.Add(requestedModel!);
            foreach (var m in new[]
                     {
                         requestedModel ?? effectiveModel,
                         primary,
                         "cohere/north-mini-code:free",
                         "liquid/lfm-2.5-2.6b:free",
                         "recursive/flint-v1.0:free",
                         "kilo-auto/free",
                     })
            {
                if (!string.IsNullOrWhiteSpace(m) && !candidates.Contains(m!, StringComparer.OrdinalIgnoreCase))
                {
                    candidates.Add(m!);
                }
            }

            HttpResponseMessage? upstream = null;
            string? lastError = null;
            var usedModel = primary;

            foreach (var candidate in candidates)
            {
                obj["model"] = candidate;
                using var attempt = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/chat/completions")
                {
                    Content = new StringContent(obj.ToJsonString(), Encoding.UTF8, "application/json"),
                };
                attempt.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                var key = AiProviders.ApiKeyFor(config);
                if (!string.IsNullOrWhiteSpace(key))
                {
                    attempt.Headers.TryAddWithoutValidation("authorization", $"Bearer {key}");
                }

                try
                {
                    var response = await http.SendAsync(attempt, HttpCompletionOption.ResponseHeadersRead, ct);
                    if (response.IsSuccessStatusCode)
                    {
                        upstream = response;
                        usedModel = candidate;
                        break;
                    }

                    lastError = $"HTTP {(int)response.StatusCode}: {Truncate(await response.Content.ReadAsStringAsync(ct), 300)}";
                    response.Dispose();
                    log.Debug($"DSH 桥接模型 {candidate} 失败（{lastError}），尝试下一个");
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                    log.Debug($"DSH 桥接模型 {candidate} 异常：{ex.Message}");
                }
            }

            if (upstream is null)
            {
                ctx.Response.StatusCode = 502;
                await ctx.Response.WriteAsJsonAsync(new { error = new { message = $"全部免费模型均不可用：{lastError}" } }, ct);
                return;
            }

            if (!string.Equals(usedModel, primary, StringComparison.OrdinalIgnoreCase))
            {
                log.Info($"DSH 桥接已降级到模型 {usedModel}");
            }

            using (upstream)
            {
                if (!upstream.IsSuccessStatusCode)
                {
                    var errorText = await upstream.Content.ReadAsStringAsync(ct);
                    log.Error($"DSH 桥接上游失败 HTTP {(int)upstream.StatusCode}: {Truncate(errorText, 600)}");
                    ctx.Response.StatusCode = (int)upstream.StatusCode;
                    ctx.Response.ContentType = "application/json";
                    await ctx.Response.WriteAsync(errorText, ct);
                    return;
                }

                if (!wantsStream)
                {
                    var json = await upstream.Content.ReadAsStringAsync(ct);
                    ctx.Response.ContentType = "application/json";
                    await ctx.Response.WriteAsync(json, ct);
                    return;
                }

                // 把非流式结果合成为标准 SSE（DSH 的 pi-ai 走 openai-completions 流式协议）。
                var finalJson = await upstream.Content.ReadAsStringAsync(ct);
                ctx.Response.ContentType = "text/event-stream";
                ctx.Response.Headers.CacheControl = "no-cache";
                await WriteSyntheticStreamAsync(ctx, finalJson, ct);
            }
        });
    }

    private static string Truncate(string text, int max) =>
        string.IsNullOrEmpty(text) ? string.Empty : text.Length <= max ? text : text[..max] + "…";

    /// <summary>把一次非流式 chat.completion 结果合成为 OpenAI SSE 增量流。</summary>
    private static async Task WriteSyntheticStreamAsync(HttpContext ctx, string upstreamJson, CancellationToken ct)
    {
        var response = ctx.Response;
        var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        async Task SendAsync(JsonObject payload)
        {
            await response.WriteAsync($"data: {payload.ToJsonString()}\n\n", ct);
            await response.Body.FlushAsync(ct);
        }

        JsonNode? root = null;
        try { root = JsonNode.Parse(upstreamJson); } catch { /* 非 JSON 就当作纯文本内容 */ }

        var id = root?["id"]?.GetValue<string>() ?? $"chatcmpl-{Guid.NewGuid():N}";
        var model = root?["model"]?.GetValue<string>() ?? "deearthx";
        var choice = root?["choices"]?[0];
        var message = choice?["message"];

        JsonObject Chunk(JsonNode? delta, string? finishReason = null) => new()
        {
            ["id"] = id,
            ["object"] = "chat.completion.chunk",
            ["created"] = created,
            ["model"] = model,
            ["choices"] = new JsonArray(new JsonObject
            {
                ["index"] = 0,
                ["delta"] = delta,
                ["finish_reason"] = finishReason,
            }),
        };

        // 首块：角色
        await SendAsync(Chunk(new JsonObject { ["role"] = "assistant", ["content"] = string.Empty }));

        // 文本内容
        var content = message?["content"]?.GetValue<string>();
        if (!string.IsNullOrEmpty(content))
        {
            await SendAsync(Chunk(new JsonObject { ["content"] = content }));
        }

        // 工具调用（DSH 智能体依赖）：一次性下发完整 tool_calls 增量
        if (message?["tool_calls"] is JsonArray toolCalls && toolCalls.Count > 0)
        {
            var normalized = new JsonArray();
            var index = 0;
            foreach (var call in toolCalls)
            {
                normalized.Add(new JsonObject
                {
                    ["index"] = index++,
                    ["id"] = call?["id"]?.GetValue<string>() ?? $"call_{Guid.NewGuid():N}",
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = call?["function"]?["name"]?.GetValue<string>() ?? string.Empty,
                        ["arguments"] = call?["function"]?["arguments"]?.GetValue<string>() ?? "{}",
                    },
                });
            }
            await SendAsync(Chunk(new JsonObject { ["tool_calls"] = normalized }));
        }

        await SendAsync(Chunk(new JsonObject(), "stop"));
        await response.WriteAsync("data: [DONE]\n\n", ct);
        await response.Body.FlushAsync(ct);
    }
}
