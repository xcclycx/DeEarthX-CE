using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DeEarthX.Web.Diagnostics;

/// <summary>一键诊断包的依赖注册与 HTTP 路由（SUG-3）。</summary>
public static class DiagnosticRoutes
{
    public static IServiceCollection AddDiagnosticBundle(this IServiceCollection services)
    {
        services.AddSingleton<DiagnosticBundleService>();
        return services;
    }

    public static void MapDiagnosticRoutes(this WebApplication app, JsonSerializerOptions jsonOpts)
    {
        // 生成前预览：将包含哪些分组、哪些字段会脱敏、输出到哪个目录。
        app.MapGet("/diagnostics/preview", (DiagnosticBundleService service) =>
            Results.Json(new { status = 200, data = service.Preview() }, jsonOpts));

        // 生成诊断包（本地 zip，不上传）。
        app.MapPost("/diagnostics/package", async (HttpRequest req, DiagnosticBundleService service, CancellationToken ct) =>
        {
            List<string>? include = null;
            try
            {
                if (req.ContentLength is > 0)
                {
                    using var doc = await JsonDocument.ParseAsync(req.Body, cancellationToken: ct);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object
                        && doc.RootElement.TryGetProperty("include", out var arr)
                        && arr.ValueKind == JsonValueKind.Array)
                    {
                        include = arr.EnumerateArray()
                            .Where(e => e.ValueKind == JsonValueKind.String)
                            .Select(e => e.GetString() ?? string.Empty)
                            .Where(s => s.Length > 0)
                            .ToList();
                    }
                }
            }
            catch (JsonException)
            {
                return Results.Json(new { status = 400, message = "请求体不是合法的 JSON" }, jsonOpts);
            }

            try
            {
                var result = await service.CreateAsync(include, ct);
                return Results.Json(new { status = 200, data = result }, jsonOpts);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return Results.Json(new { status = 500, message = $"生成诊断包失败：{ex.Message}" }, jsonOpts);
            }
        });

        app.MapGet("/diagnostics/list", (DiagnosticBundleService service) =>
            Results.Json(new { status = 200, data = service.ListBundles() }, jsonOpts));

        app.MapGet("/diagnostics/folder", (DiagnosticBundleService service) =>
        {
            try
            {
                Directory.CreateDirectory(service.OutputDirectory);
                if (!OperatingSystem.IsWindows())
                {
                    Process.Start(new ProcessStartInfo("xdg-open", $"\"{service.OutputDirectory}\"") { UseShellExecute = true });
                }
                else
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{service.OutputDirectory}\"") { UseShellExecute = true });
                }

                return Results.Json(new { status = 200, message = "文件夹已打开", data = new { directory = service.OutputDirectory } }, jsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { status = 500, message = $"打开文件夹失败：{ex.Message}" }, jsonOpts);
            }
        });
    }
}
