using System.Text.Json;
using DeEarthX.Core.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DeEarthX.Web.Dsh;

/// <summary>DSH（DeepSeek Harness）内嵌集成：运行时启动、历史查看、插件识别、目录迁移。</summary>
public static class DshRoutes
{
    public static IServiceCollection AddDshMode(this IServiceCollection services)
    {
        services.AddSingleton<WorkspaceBackupService>();
        services.AddSingleton<DshWorkspaceStore>();
        services.AddSingleton<DshManager>();
        services.AddSingleton<DshPluginDetector>();
        services.AddSingleton<DshHistory>();
        return services;
    }

    public static void MapDshRoutes(this WebApplication app, JsonSerializerOptions jsonOpts)
    {
        // ─────────────────────────────── 运行时状态与生命周期

        app.MapGet("/dsh/status", (DshManager dsh) =>
            Results.Json(new { status = 200, data = dsh.GetStatus() }, jsonOpts));

        app.MapPost("/dsh/start", async (HttpRequest req, DshManager dsh, CancellationToken ct) =>
        {
            try
            {
                var url = await dsh.StartAsync(ct);

                // 启动后 DSH 才创建 profile，此时同步主题（让界面跟随本软件主题）。
                string? theme = null;
                try
                {
                    using var reader = new StreamReader(req.Body);
                    var body = await reader.ReadToEndAsync(ct);
                    if (!string.IsNullOrWhiteSpace(body))
                    {
                        using var doc = JsonDocument.Parse(body);
                        if (doc.RootElement.TryGetProperty("theme", out var t)) theme = t.GetString();
                    }
                }
                catch { /* 没有 body 就不同步 */ }

                dsh.ApplyTheme(theme);
                return Results.Json(new { status = 200, data = new { url, message = "DSH 已启动" } }, jsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { status = 500, message = ex.Message }, jsonOpts);
            }
        });

        // 主题跟随：本软件切换明暗时调用，DSH 会热更新
        app.MapPost("/dsh/theme", async (HttpRequest req, DshManager dsh, CancellationToken ct) =>
        {
            using var reader = new StreamReader(req.Body);
            var body = await reader.ReadToEndAsync(ct);
            string? value = null;
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                if (doc.RootElement.TryGetProperty("value", out var v)) value = v.GetString();
            }
            catch { /* 忽略 */ }

            dsh.ApplyTheme(value);
            return Results.Json(new { status = 200, data = new { value } }, jsonOpts);
        });

        app.MapPost("/dsh/stop", (DshManager dsh) =>
        {
            dsh.Stop();
            return Results.Json(new { status = 200, message = "DSH 已停止" }, jsonOpts);
        });

        app.MapGet("/dsh/url", (DshManager dsh) =>
            Results.Json(new { status = 200, data = new { url = dsh.CurrentUrl() } }, jsonOpts));

        // ─────────────────────────────── 设置（运行时路径 / 数据目录 / 审核开关）

        app.MapGet("/dsh/settings", (DshManager dsh) =>
        {
            var settings = dsh.LoadSettings();
            return Results.Json(new
            {
                status = 200,
                data = new
                {
                    home = dsh.ResolveHome(settings),
                    runtimeEntry = settings.RuntimeEntry ?? string.Empty,
                    nodePath = settings.NodePath ?? string.Empty,
                    port = settings.Port,
                    skipReview = settings.SkipReview,
                    errorAutoSend = settings.ErrorAutoSend,
                    errorIncludeSystemInfo = settings.ErrorIncludeSystemInfo,
                },
            }, jsonOpts);
        });

        app.MapPut("/dsh/settings", async (HttpRequest req, DshManager dsh, CancellationToken ct) =>
        {
            using var reader = new StreamReader(req.Body);
            var body = await reader.ReadToEndAsync(ct);
            var incoming = JsonSerializer.Deserialize<DshSettings>(body, jsonOpts)
                           ?? throw new InvalidOperationException("无效的设置");

            var current = dsh.LoadSettings();
            current.RuntimeEntry = string.IsNullOrWhiteSpace(incoming.RuntimeEntry) ? null : incoming.RuntimeEntry!.Trim();
            current.NodePath = string.IsNullOrWhiteSpace(incoming.NodePath) ? null : incoming.NodePath!.Trim();
            current.Port = incoming.Port <= 0 ? 0 : incoming.Port;
            current.SkipReview = incoming.SkipReview;
            // Home 通过 /dsh/migrate 修改，这里不接受直接覆盖
            dsh.SaveRuntimeSettings(current);

            return Results.Json(new { status = 200, message = "设置已保存" }, jsonOpts);
        });

        // ─────────────────────────────── 数据目录迁移

        app.MapPost("/dsh/migrate", async (HttpRequest req, DshManager dsh, CancellationToken ct) =>
        {
            using var reader = new StreamReader(req.Body);
            var body = await reader.ReadToEndAsync(ct);
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            var dir = doc.RootElement.TryGetProperty("dir", out var d) ? d.GetString() : null;

            if (string.IsNullOrWhiteSpace(dir))
            {
                return Results.Json(new { status = 400, message = "缺少 dir 参数" }, jsonOpts);
            }

            try
            {
                var result = dsh.MigrateHome(dir!);
                return Results.Json(new { status = 200, data = result }, jsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { status = 400, message = ex.Message }, jsonOpts);
            }
        });

        // ─────────────────────────────── 插件 DSH 识别

        app.MapGet("/dsh/detect", (DshPluginDetector detector, IAppDirectoryProvider dirs) =>
        {
            var pluginsRoot = Path.Combine(dirs.GetAppDirectory(), "plugins");
            var results = detector.DetectAll(pluginsRoot);

            return Results.Json(new
            {
                status = 200,
                data = new
                {
                    pluginsRoot,
                    total = results.Count,
                    dshPlugins = results.Count(r => r.UsesDsh),
                    items = results.Select(r => new
                    {
                        pluginId = r.PluginId,
                        path = r.Path,
                        usesDsh = r.UsesDsh,
                        evidence = r.Evidence,
                    }),
                },
            }, jsonOpts);
        });

        // ─────────────────────────────── 历史（DSH 未运行时也可查看）

        app.MapGet("/dsh/history", (DshHistory history, int? limit) =>
            Results.Json(new
            {
                status = 200,
                data = history.List(limit is > 0 and <= 200 ? limit.Value : 50).Select(s => new
                {
                    id = s.Id,
                    title = s.Title,
                    updatedAt = s.UpdatedAt,
                    source = s.Source,
                    path = s.Path,
                    preview = s.Preview,
                }),
            }, jsonOpts));

        // ─────────────────────────────── 报错提示词（跳转 AI 模式时自动填写）

        app.MapGet("/dsh/error-prompt", (DshManager dsh, string? message, string? detail) =>
        {
            var settings = dsh.LoadSettings();
            var workspace = dsh.ResolveWorkspace();

            var errorText = string.IsNullOrWhiteSpace(message) ? "（未捕获到具体错误信息）" : message!.Trim();
            if (!string.IsNullOrWhiteSpace(detail))
            {
                errorText += "\n" + detail!.Trim();
            }

            var builder = new System.Text.StringBuilder();
            builder.AppendLine("# 要求");
            builder.AppendLine();
            builder.AppendLine("修复错误");
            builder.AppendLine();
            builder.AppendLine("# 错误信息");
            builder.AppendLine();
            builder.AppendLine(errorText);
            builder.AppendLine();
            builder.AppendLine("# 系统信息");
            builder.AppendLine();

            if (settings.ErrorIncludeSystemInfo)
            {
                builder.AppendLine($"- 软件：DeEarthX-CE（AI 模式 / 内嵌 DSH）");
                builder.AppendLine($"- 系统：{Environment.OSVersion.VersionString}（{System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}）");
                builder.AppendLine($"- 运行时：.NET {Environment.Version}");
                builder.AppendLine($"- 工作区：{workspace}");
                builder.AppendLine($"- 出现时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            }

            return Results.Json(new
            {
                status = 200,
                data = new
                {
                    prompt = builder.ToString().TrimEnd(),
                    autoSend = settings.ErrorAutoSend,
                    includeSystemInfo = settings.ErrorIncludeSystemInfo,
                },
            }, jsonOpts);
        });

        app.MapPut("/dsh/prompt-settings", async (HttpRequest req, DshManager dsh, CancellationToken ct) =>
        {
            using var reader = new StreamReader(req.Body);
            var body = await reader.ReadToEndAsync(ct);
            var settings = dsh.LoadSettings();

            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                if (doc.RootElement.TryGetProperty("autoSend", out var a)) settings.ErrorAutoSend = a.GetBoolean();
                if (doc.RootElement.TryGetProperty("includeSystemInfo", out var i)) settings.ErrorIncludeSystemInfo = i.GetBoolean();
            }
            catch (Exception ex)
            {
                return Results.Json(new { status = 400, message = $"无效的设置：{ex.Message}" }, jsonOpts);
            }

            dsh.SaveRuntimeSettings(settings);
            return Results.Json(new
            {
                status = 200,
                data = new { autoSend = settings.ErrorAutoSend, includeSystemInfo = settings.ErrorIncludeSystemInfo },
            }, jsonOpts);
        });

        // ─────────────────────────────── 工作区

        app.MapGet("/dsh/workspace", (DshManager dsh) =>
            Results.Json(new { status = 200, data = dsh.GetWorkspaceInfo() }, jsonOpts));

        app.MapPut("/dsh/workspace", async (HttpRequest req, DshManager dsh, CancellationToken ct) =>
        {
            using var reader = new StreamReader(req.Body);
            var body = await reader.ReadToEndAsync(ct);
            string? dir = null;
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                if (doc.RootElement.TryGetProperty("dir", out var d)) dir = d.GetString();
            }
            catch { /* 交给下面校验 */ }

            try
            {
                var workspace = dsh.SetWorkspace(dir ?? string.Empty);

                // 若 DSH 正在运行，立刻重启，使新的工作区在 DSH 中立即生效
                // （DSH 在启动时读取 workspace 存储并决定默认工作区）。
                string? url = null;
                var restarted = false;
                if (dsh.IsRunning())
                {
                    dsh.Stop();
                    try
                    {
                        url = await dsh.StartAsync(ct);
                        restarted = true;
                    }
                    catch (Exception ex)
                    {
                        return Results.Json(new
                        {
                            status = 200,
                            data = new { workspace, restarted = false, warning = $"DSH 重启失败，请手动点「启动」：{ex.Message}" },
                        }, jsonOpts);
                    }
                }

                return Results.Json(new { status = 200, data = new { workspace, restarted, url } }, jsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { status = 400, message = ex.Message }, jsonOpts);
            }
        });

        // ─────────────────────────────── 工作区备份（自动 / 手动）

        app.MapGet("/dsh/backups", (WorkspaceBackupService backups, int? limit) =>
            Results.Json(new
            {
                status = 200,
                data = backups.List(limit is > 0 and <= 200 ? limit.Value : 100).Select(m => new
                {
                    id = m.Id,
                    type = m.Type,
                    createdAt = m.CreatedAt,
                    workspace = m.Workspace,
                    fileCount = m.FileCount,
                    totalBytes = m.TotalBytes,
                    skippedCount = m.SkippedCount,
                    note = m.Note,
                    added = m.Added,
                    modified = m.Modified,
                    deleted = m.Deleted,
                    restored = m.Restored,
                }),
            }, jsonOpts));

        app.MapPost("/dsh/backups", (DshManager dsh, WorkspaceBackupService backups) =>
        {
            try
            {
                var workspace = dsh.ResolveWorkspace();
                var manifest = backups.Create(workspace, "manual", "用户手动备份");
                return Results.Json(new
                {
                    status = 200,
                    data = new
                    {
                        id = manifest.Id,
                        type = manifest.Type,
                        workspace = manifest.Workspace,
                        fileCount = manifest.FileCount,
                        added = manifest.Added.Count,
                        modified = manifest.Modified.Count,
                        deleted = manifest.Deleted.Count,
                    },
                }, jsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { status = 400, message = ex.Message }, jsonOpts);
            }
        });

        app.MapPost("/dsh/backups/{id}/restore", (string id, WorkspaceBackupService backups) =>
        {
            try
            {
                var manifest = backups.Restore(id);
                return Results.Json(new
                {
                    status = 200,
                    data = new { id = manifest.Id, restored = manifest.Restored.Count, workspace = manifest.Workspace },
                }, jsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { status = 400, message = ex.Message }, jsonOpts);
            }
        });

        app.MapGet("/dsh/history/read", (string path, DshHistory history) =>
        {
            try
            {
                return Results.Json(new { status = 200, data = new { path, content = history.ReadSession(path) } }, jsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { status = 400, message = ex.Message }, jsonOpts);
            }
        });
    }
}
