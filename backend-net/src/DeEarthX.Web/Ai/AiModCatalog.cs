using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DeEarthX.Core.Abstractions;

namespace DeEarthX.Web.Ai;

/// <summary>一个本地模组文件的信息。</summary>
public sealed record AiLocalMod(
    string FileName,
    string FilePath,
    string? ModId,
    string? Version,
    string? Loader);

/// <summary>模组查询结果：本地打包信息 + 云端注册表（Galaxy）是否存在。</summary>
public sealed record AiModQueryResult(
    string Query,
    bool Exists,
    IReadOnlyList<string> Versions,
    IReadOnlyList<AiLocalMod> LocalFiles,
    AiGalaxyModInfo? Galaxy,
    string? Note);

public sealed record AiGalaxyModInfo(
    bool Exists,
    string? ModId,
    bool ClientOk,
    bool ServerOk,
    string? Status,
    string? Raw);

/// <summary>
/// 供 AI 调用的模组信息目录。
///
/// 数据来源：
/// <list type="bullet">
///   <item>本地整合包 <c>instance/&lt;包名&gt;/mods/*.jar</c> —— 解析 fabric.mod.json / mods.toml 得到 modId 与版本号；</item>
///   <item>Galaxy 注册表 <c>GET {ApiBase}/api/mod/{modId}</c> —— 判断某个模组是否已收录、客户端/服务端可用性。</item>
/// </list>
/// </summary>
public sealed class AiModCatalog
{
    private const string DefaultGalaxyBase = "https://galaxy.xcclyc.com.cn";

    private static readonly Regex TomlModId = new(@"modId\s*=\s*""([^""]+)""", RegexOptions.Compiled);
    private static readonly Regex TomlVersion = new(@"version\s*=\s*""([^""]+)""", RegexOptions.Compiled);

    private readonly IAppDirectoryProvider _dirs;
    private readonly ILogService _log;
    private readonly HttpClient _http;

    public AiModCatalog(IAppDirectoryProvider dirs, ILogService log)
    {
        _dirs = dirs;
        _log = log;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("DeEarthX-AiMode/1.0");
    }

    private string InstanceRoot => Path.Combine(_dirs.GetAppDirectory(), "instance");

    /// <summary>列出全部整合包实例目录。</summary>
    public IReadOnlyList<string> ListInstances()
    {
        try
        {
            if (!Directory.Exists(InstanceRoot)) return Array.Empty<string>();
            return Directory.EnumerateDirectories(InstanceRoot)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            _log.Error("列出整合包实例失败", ex);
            return Array.Empty<string>();
        }
    }

    /// <summary>扫描某个 mods 目录（或全部实例）里的本地模组。</summary>
    public IReadOnlyList<AiLocalMod> ScanLocalMods(string? modsDir = null)
    {
        var dirs = new List<string>();

        if (!string.IsNullOrWhiteSpace(modsDir))
        {
            dirs.Add(modsDir!);
        }
        else
        {
            foreach (var instance in ListInstances())
            {
                var mods = Path.Combine(instance, "mods");
                if (Directory.Exists(mods)) dirs.Add(mods);
            }
        }

        var result = new List<AiLocalMod>();
        foreach (var dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.EnumerateFiles(dir, "*.jar", SearchOption.TopDirectoryOnly))
                {
                    var info = ReadModInfo(file);
                    if (info is not null) result.Add(info);
                }
            }
            catch (Exception ex)
            {
                _log.Debug($"扫描模组目录失败 {dir}: {ex.Message}");
            }
        }

        return result;
    }

    /// <summary>查询模组：本地版本号 + Galaxy 是否存在。</summary>
    public async Task<AiModQueryResult> QueryAsync(string modId, string? modsDir, CancellationToken ct)
    {
        var key = (modId ?? string.Empty).Trim();
        if (key.Length == 0)
        {
            return new AiModQueryResult(string.Empty, false, Array.Empty<string>(), Array.Empty<AiLocalMod>(), null, "缺少 modId");
        }

        var local = ScanLocalMods(modsDir)
            .Where(m => string.Equals(m.ModId, key, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // 文件名里可能带 modid（未解析元数据时也能命中）。
        if (local.Count == 0)
        {
            local = ScanLocalMods(modsDir)
                .Where(m => m.FileName.Contains(key, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var versions = local
            .Select(m => m.Version)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var galaxy = await QueryGalaxyAsync(key, ct).ConfigureAwait(false);
        var exists = local.Count > 0 || galaxy?.Exists == true;

        var note = local.Count > 0
            ? $"本地整合包中找到 {local.Count} 个文件，版本 {string.Join(", ", versions.DefaultIfEmpty("未知"))}"
            : galaxy?.Exists == true
                ? "本地未找到，但 Galaxy 注册表已收录该模组"
                : "本地与 Galaxy 注册表均未找到该模组";

        return new AiModQueryResult(key, exists, versions, local, galaxy, note);
    }

    private async Task<AiGalaxyModInfo?> QueryGalaxyAsync(string modId, CancellationToken ct)
    {
        var baseUrl = (Environment.GetEnvironmentVariable("GALAXY_API_BASE") ?? DefaultGalaxyBase).TrimEnd('/');
        var url = $"{baseUrl}/api/mod/{Uri.EscapeDataString(modId)}";

        try
        {
            using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                // 404 = 未收录，属于确定结论而非故障。
                if ((int)response.StatusCode == 404)
                {
                    return new AiGalaxyModInfo(false, modId, false, false, "not-found", null);
                }
                return new AiGalaxyModInfo(false, modId, false, false, $"http-{(int)response.StatusCode}", Truncate(text, 200));
            }

            var root = JsonNode.Parse(text);
            var data = root?["data"] ?? root;
            var actualId = data?["modId"]?.GetValue<string>() ?? modId;
            var status = data?["status"]?.ToString();

            return new AiGalaxyModInfo(
                Exists: true,
                ModId: actualId,
                ClientOk: data?["clientOk"]?.GetValue<bool>() ?? false,
                ServerOk: data?["serverOk"]?.GetValue<bool>() ?? false,
                Status: status,
                Raw: Truncate(text, 400));
        }
        catch (Exception ex)
        {
            _log.Debug($"查询 Galaxy 模组失败 {modId}: {ex.Message}");
            return null;
        }
    }

    /// <summary>从 jar 里读取 modId / version / loader；读不到返回 null。</summary>
    private AiLocalMod? ReadModInfo(string filePath)
    {
        var fileName = Path.GetFileName(filePath);

        try
        {
            using var zip = ZipFile.OpenRead(filePath);

            // Fabric / Quilt
            var fabric = zip.GetEntry("fabric.mod.json");
            if (fabric is not null)
            {
                using var stream = fabric.Open();
                var node = JsonNode.Parse(stream);
                var id = node?["id"]?.GetValue<string>();
                var version = node?["version"]?.GetValue<string>();
                return new AiLocalMod(fileName, filePath, id, version, "fabric");
            }

            // Forge / NeoForge
            foreach (var (entryName, loader) in new[]
                     {
                         ("META-INF/neoforge.mods.toml", "neoforge"),
                         ("META-INF/mods.toml", "forge"),
                     })
            {
                var entry = zip.GetEntry(entryName);
                if (entry is null) continue;

                using var reader = new StreamReader(entry.Open());
                var toml = reader.ReadToEnd();
                var idMatch = TomlModId.Match(toml);
                var versionMatch = TomlVersion.Match(toml);
                return new AiLocalMod(
                    fileName,
                    filePath,
                    idMatch.Success ? idMatch.Groups[1].Value : null,
                    versionMatch.Success ? versionMatch.Groups[1].Value : null,
                    loader);
            }

            return new AiLocalMod(fileName, filePath, null, null, "unknown");
        }
        catch (Exception ex)
        {
            _log.Debug($"读取模组元数据失败 {fileName}: {ex.Message}");
            return new AiLocalMod(fileName, filePath, null, null, "unreadable");
        }
    }

    private static string Truncate(string text, int max) =>
        string.IsNullOrEmpty(text) ? string.Empty : text.Length <= max ? text : text[..max] + "…";
}
