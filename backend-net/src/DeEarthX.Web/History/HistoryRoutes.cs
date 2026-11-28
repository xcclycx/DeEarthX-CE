using System.Diagnostics;
using System.Text.Json;
using DeEarthX.Dex;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DeEarthX.Web.History;

/// <summary>转换记录（SUG-2）的 HTTP 路由。存储层由 DeEarthX.Dex 注册。</summary>
public static class HistoryRoutes
{
    public static void MapHistoryRoutes(this WebApplication app, JsonSerializerOptions jsonOpts)
    {
        app.MapGet("/history", (HttpRequest req, ConversionHistoryStore store) =>
        {
            var limit = int.TryParse(req.Query["limit"].ToString(), out var parsed) ? parsed : 50;
            var records = store.List(limit);
            return Results.Json(new { status = 200, data = new { total = records.Count, records } }, jsonOpts);
        });

        app.MapGet("/history/{id}", (string id, ConversionHistoryStore store) =>
        {
            var record = store.Get(id);
            return record is null
                ? Results.Json(new { status = 404, message = "记录不存在" }, jsonOpts, null, 404)
                : Results.Json(new { status = 200, data = record }, jsonOpts);
        });

        app.MapDelete("/history/{id}", (string id, ConversionHistoryStore store) =>
        {
            var removed = store.Delete(id);
            return removed
                ? Results.Json(new { status = 200, message = "已删除" }, jsonOpts)
                : Results.Json(new { status = 404, message = "记录不存在" }, jsonOpts, null, 404);
        });

        app.MapPost("/history/clear", (ConversionHistoryStore store) =>
            Results.Json(new { status = 200, message = $"已清空 {store.Clear()} 条记录" }, jsonOpts));

        // 打开该次转换的输出目录（不存在时给出明确 404，而不是 500）。
        app.MapGet("/history/{id}/folder", (string id, ConversionHistoryStore store) =>
        {
            var record = store.Get(id);
            if (record?.OutputPath is null || !Directory.Exists(record.OutputPath))
            {
                return Results.Json(new { status = 404, message = "输出目录不存在（可能已被移动或清理）" }, jsonOpts, null, 404);
            }

            try
            {
                if (OperatingSystem.IsWindows())
                {
                    System.Diagnostics.Process.Start(new ProcessStartInfo("explorer.exe", $"\"{record.OutputPath}\"") { UseShellExecute = true });
                }
                else
                {
                    System.Diagnostics.Process.Start(new ProcessStartInfo("xdg-open", $"\"{record.OutputPath}\"") { UseShellExecute = true });
                }

                return Results.Json(new { status = 200, message = "文件夹已打开", data = new { directory = record.OutputPath } }, jsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { status = 500, message = $"打开文件夹失败：{ex.Message}" }, jsonOpts);
            }
        });
    }
}
