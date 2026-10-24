using System.Text.Json;
using DeEarthX.Infrastructure.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DeEarthX.Web.Ai;

/// <summary>AI 模式的依赖注册与 HTTP 路由。</summary>
public static class AiModeRoutes
{
    /// <summary>注册 AI 模式所需服务（全部无状态/单例，按需读写配置与提案文件）。</summary>
    public static IServiceCollection AddAiMode(this IServiceCollection services)
    {
        services.AddSingleton<AiConfigStore>();
        services.AddSingleton<AiModelClient>();
        services.AddSingleton<AiModCatalog>();
        services.AddSingleton<AiProposalStore>();
        services.AddSingleton<AiAgentService>();
        return services;
    }

    public static void MapAiRoutes(this WebApplication app, JsonSerializerOptions jsonOpts)
    {
        // ─────────────────────────────────────────── 配置

        app.MapGet("/ai/config", (AiConfigStore store) =>
        {
            var config = store.Load();
            return Results.Json(new { status = 200, data = store.ToView(config) }, jsonOpts);
        });

        app.MapPut("/ai/config", async (HttpRequest req, AiConfigStore store, CancellationToken ct) =>
        {
            var incoming = await JsonSerializer.DeserializeAsync<AiConfig>(req.Body, jsonOpts, ct);
            if (incoming is null)
            {
                return Results.Json(new { status = 400, message = "无效的配置" }, jsonOpts);
            }

            var current = store.Load();

            // 前端不回传明文 Key；留空表示“保持不变”。
            if (string.IsNullOrWhiteSpace(incoming.ApiKey))
            {
                incoming.ApiKey = current.ApiKey;
            }

            incoming.Provider = AiProviders.Normalize(incoming.Provider);
            incoming.MaxRounds = Math.Clamp(incoming.MaxRounds, 1, 12);
            incoming.TimeoutSeconds = Math.Clamp(incoming.TimeoutSeconds, 10, 600);

            store.Save(incoming);
            return Results.Json(new { status = 200, data = store.ToView(incoming) }, jsonOpts);
        });

        // ─────────────────────────────────────────── 自定义提供商预设

        app.MapGet("/ai/presets", () => Results.Json(new
        {
            status = 200,
            data = AiPresets.All.Select(p => new
            {
                id = p.Id,
                name = p.Name,
                baseUrl = p.BaseUrl,
                needsKey = p.NeedsKey,
                defaultModel = p.DefaultModel,
                note = p.Note,
            }),
        }, jsonOpts));

        // ─────────────────────────────────────────── 模型清单

        app.MapGet("/ai/models", async (AiConfigStore store, AiModelClient client, CancellationToken ct) =>
        {
            var config = store.Load();
            try
            {
                var models = await client.ListModelsAsync(config, ct);
                return Results.Json(new
                {
                    status = 200,
                    data = new
                    {
                        provider = AiProviders.Normalize(config.Provider),
                        effectiveModel = AiProviders.ModelFor(config),
                        models = models.Select(m => new { id = m.Id, name = m.Display, free = m.Free }),
                    },
                }, jsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { status = 502, message = ex.Message }, jsonOpts);
            }
        });

        // ─────────────────────────────────────────── 对话

        app.MapPost("/ai/chat", async (HttpRequest req, AiAgentService agent, CancellationToken ct) =>
        {
            AiChatRequest? body;
            try
            {
                body = await JsonSerializer.DeserializeAsync<AiChatRequest>(req.Body, jsonOpts, ct);
            }
            catch (Exception ex)
            {
                return Results.Json(new { status = 400, message = $"无效的请求: {ex.Message}" }, jsonOpts);
            }

            if (body is null || string.IsNullOrWhiteSpace(body.Message))
            {
                return Results.Json(new { status = 400, message = "缺少 message" }, jsonOpts);
            }

            try
            {
                var result = await agent.ChatAsync(body, ct);
                return Results.Json(new { status = 200, data = result }, jsonOpts);
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("未启用", StringComparison.Ordinal))
            {
                return Results.Json(new { status = 400, message = ex.Message }, jsonOpts);
            }
            catch (Exception ex)
            {
                // 上游调用失败（鉴权/限流/超时/网络）统一按网关错误返回。
                return Results.Json(new { status = 502, message = ex.Message }, jsonOpts);
            }
        });

        // ─────────────────────────────────────────── 变更提案（人工审核闸门）

        app.MapGet("/ai/proposals", (AiProposalStore store) =>
        {
            var items = store.Load()
                .OrderByDescending(p => p.CreatedAt)
                .Select(p => new
                {
                    id = p.Id,
                    kind = p.Kind,
                    title = p.Title,
                    reason = p.Reason,
                    status = p.Status,
                    createdAt = p.CreatedAt,
                    decidedAt = p.DecidedAt,
                    path = p.Path,
                    url = p.Url,
                    fileName = p.FileName,
                    targetDir = p.TargetDir,
                    content = p.Content,
                    error = p.Error,
                    appliedBytes = p.AppliedBytes,
                });

            return Results.Json(new { status = 200, data = items }, jsonOpts);
        });

        app.MapPost("/ai/proposals/{id}/approve", async (string id, AiProposalStore store, CancellationToken ct) =>
        {
            try
            {
                var item = await store.ApproveAsync(id, ct);
                return Results.Json(new
                {
                    status = 200,
                    data = new { id = item.Id, status = item.Status, error = item.Error, appliedBytes = item.AppliedBytes },
                }, jsonOpts);
            }
            catch (InvalidOperationException ex)
            {
                return Results.Json(new { status = 400, message = ex.Message }, jsonOpts);
            }
        });

        app.MapPost("/ai/proposals/{id}/reject", (string id, AiProposalStore store) =>
        {
            try
            {
                var item = store.Reject(id);
                return Results.Json(new { status = 200, data = new { id = item.Id, status = item.Status } }, jsonOpts);
            }
            catch (InvalidOperationException ex)
            {
                return Results.Json(new { status = 400, message = ex.Message }, jsonOpts);
            }
        });

        // ─────────────────────────────────────────── AI 可调用的模组查询 API

        // 这是「AI 自己能调用的 API」的对外形态：既供模型内部工具使用，
        // 也允许前端/用户直接查询，便于核对 AI 给出的模组版本结论。
        app.MapGet("/ai-tools/mod/{modId}", async (string modId, string? dir, AiModCatalog mods, CancellationToken ct) =>
        {
            var result = await mods.QueryAsync(modId, dir, ct);
            return Results.Json(new
            {
                status = 200,
                data = new
                {
                    exists = result.Exists,
                    modId = result.Query,
                    versions = result.Versions,
                    localFiles = result.LocalFiles.Select(f => new
                    {
                        fileName = f.FileName,
                        filePath = f.FilePath,
                        modId = f.ModId,
                        version = f.Version,
                        loader = f.Loader,
                    }),
                    galaxy = result.Galaxy is null ? null : new
                    {
                        exists = result.Galaxy.Exists,
                        clientOk = result.Galaxy.ClientOk,
                        serverOk = result.Galaxy.ServerOk,
                        status = result.Galaxy.Status,
                    },
                    note = result.Note,
                },
            }, jsonOpts);
        });

        // ─────────────────────────────────────────── 报错后的 AI 提示

        app.MapGet("/ai/suggest", (AiConfigStore store) =>
        {
            var config = store.Load();
            var recent = ErrorRingBuffer.Snapshot(5, onlyUnacknowledged: true);
            var latest = recent.LastOrDefault();

            return Results.Json(new
            {
                status = 200,
                data = new
                {
                    enabled = config.Enabled,
                    autoSuggest = config.AutoSuggest,
                    suggest = config.Enabled && config.AutoSuggest && latest is not null,
                    errorCount = recent.Count,
                    latestError = latest is null ? null : new
                    {
                        id = latest.Id,
                        message = latest.Message,
                        detail = latest.Detail,
                        level = latest.Level,
                        timestamp = latest.Timestamp,
                    },
                    provider = AiProviders.Normalize(config.Provider),
                    model = AiProviders.ModelFor(config),
                },
            }, jsonOpts);
        });
    }
}
