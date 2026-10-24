using System.Text.Json;
using System.Text.RegularExpressions;
using DeEarthX.Core.Abstractions;

namespace DeEarthX.Web.Dsh;

/// <summary>某个插件是否使用 DSH 的检测结果。</summary>
public sealed record DshDetectionResult(
    string PluginId,
    string Path,
    bool UsesDsh,
    IReadOnlyList<string> Evidence);

/// <summary>
/// 插件 DSH 识别器：扫描插件目录里的文件，判断它是否基于 DeepSeek Harness 构建。
///
/// 判定依据（命中任意一条即视为使用 DSH）：
/// <list type="bullet">
///   <item>DSH 插件清单：<c>dsh-plugin.json</c>、<c>cordis.patch.yml</c>、<c>cordis.yml</c>；</item>
///   <item><c>package.json</c> 依赖里出现 <c>@deepseek-ai/</c>、<c>dsh-</c> 前缀包；</item>
///   <item>源码/脚本中出现 <c>@deepseek-ai/</c> 引入、<c>deepseek-harness</c>、<c>DSH_HOME</c> 等标记。</item>
/// </list>
/// </summary>
public sealed class DshPluginDetector
{
    private static readonly string[] DshFileNames =
    {
        "dsh-plugin.json",
        "cordis.patch.yml",
        "cordis.yml",
        "cordis.patch.yaml",
    };

    private static readonly Regex DshMarkers = new(
        @"@deepseek-ai/|deepseek-harness|DSH_HOME|dsh-plugin|dsh-web|dsh-shell",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly string[] ScannedExtensions =
    {
        ".js", ".mjs", ".cjs", ".ts", ".mts", ".cts", ".json", ".yml", ".yaml", ".md", ".html",
    };

    private readonly ILogService _log;

    public DshPluginDetector(ILogService log) => _log = log;

    /// <summary>扫描单个插件目录。</summary>
    public DshDetectionResult Detect(string pluginId, string pluginDir)
    {
        var evidence = new List<string>();

        try
        {
            if (!Directory.Exists(pluginDir))
            {
                return new DshDetectionResult(pluginId, pluginDir, false, evidence);
            }

            // 1) DSH 专用清单文件
            foreach (var name in DshFileNames)
            {
                if (File.Exists(Path.Combine(pluginDir, name)))
                {
                    evidence.Add($"存在 DSH 清单文件 {name}");
                }
            }

            // 2) package.json 依赖
            var packageJson = Path.Combine(pluginDir, "package.json");
            if (File.Exists(packageJson))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(packageJson));
                    foreach (var section in new[] { "dependencies", "devDependencies", "peerDependencies" })
                    {
                        if (!doc.RootElement.TryGetProperty(section, out var deps)) continue;
                        foreach (var dep in deps.EnumerateObject())
                        {
                            if (dep.Name.StartsWith("@deepseek-ai/", StringComparison.OrdinalIgnoreCase) ||
                                dep.Name.StartsWith("dsh-", StringComparison.OrdinalIgnoreCase))
                            {
                                evidence.Add($"{section} 依赖 {dep.Name}");
                            }
                        }
                    }

                    var name = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() : null;
                    if (name is not null && name.StartsWith("dsh-", StringComparison.OrdinalIgnoreCase))
                    {
                        evidence.Add($"包名 {name}");
                    }
                }
                catch (Exception ex)
                {
                    _log.Debug($"解析 {packageJson} 失败: {ex.Message}");
                }
            }

            // 3) 扫描源码/配置内容（限制文件数与体积，避免大插件拖慢扫描）
            var scanned = 0;
            foreach (var file in Directory.EnumerateFiles(pluginDir, "*", SearchOption.AllDirectories))
            {
                if (scanned >= 300) break;
                var ext = Path.GetExtension(file);
                if (!ScannedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase)) continue;

                try
                {
                    var info = new FileInfo(file);
                    if (info.Length > 512 * 1024) continue;

                    var text = File.ReadAllText(file);
                    scanned++;
                    var match = DshMarkers.Match(text);
                    if (match.Success)
                    {
                        evidence.Add($"{Path.GetRelativePath(pluginDir, file)} 含标记 {match.Value}");
                        if (evidence.Count >= 6) break;
                    }
                }
                catch
                {
                    // 单文件不可读时跳过。
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error($"检测插件 DSH 使用情况失败: {pluginDir}", ex);
        }

        return new DshDetectionResult(pluginId, pluginDir, evidence.Count > 0, evidence.Distinct().Take(8).ToList());
    }

    /// <summary>扫描插件根目录下的全部插件。</summary>
    public IReadOnlyList<DshDetectionResult> DetectAll(string pluginsRoot)
    {
        var results = new List<DshDetectionResult>();
        if (!Directory.Exists(pluginsRoot)) return results;

        foreach (var dir in Directory.EnumerateDirectories(pluginsRoot))
        {
            results.Add(Detect(Path.GetFileName(dir), dir));
        }

        return results;
    }
}
