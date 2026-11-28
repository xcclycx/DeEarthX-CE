using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DeEarthX.Web.Preflight;

/// <summary>开服前环境体检的依赖注册与 HTTP 路由（SUG-1）。</summary>
public static class PreflightRoutes
{
    public static IServiceCollection AddPreflight(this IServiceCollection services)
    {
        services.AddSingleton<PreflightService>();
        return services;
    }

    public static void MapPreflightRoutes(this WebApplication app, JsonSerializerOptions jsonOpts)
    {
        app.MapGet("/preflight/check", async (HttpRequest req, PreflightService service, CancellationToken ct) =>
        {
            var archive = req.Query["archive"].ToString();
            var includeNetwork = req.Query["network"].ToString() is not ("0" or "false" or "off");
            var result = await service.CheckAsync(string.IsNullOrWhiteSpace(archive) ? null : archive, includeNetwork, ct);
            return Results.Json(new { status = 200, data = result }, jsonOpts);
        });

        app.MapGet("/preflight/ping", () => Results.Json(new { status = 200, message = "preflight ready" }, jsonOpts));
    }
}
