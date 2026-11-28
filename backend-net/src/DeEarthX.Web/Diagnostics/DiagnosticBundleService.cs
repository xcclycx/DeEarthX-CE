using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DeEarthX.Core;
using DeEarthX.Core.Abstractions;
using DeEarthX.Infrastructure.Diagnostics;
using DeEarthX.Plugins;
using DeEarthX.Web.Preflight;

namespace DeEarthX.Web.Diagnostics;

/// <summary>可勾选进入诊断包的证据分组。</summary>
public sealed record DiagnosticGroup(
    string Id,
    string Title,
    string Description,
    bool Redacted,
    string? SizeHint = null);

/// <summary>诊断包预览（生成前展示将包含哪些文件、脱敏哪些内容）。</summary>
public sealed record DiagnosticPreview(
    string AppDirectory,
    string OutputDirectory,
    IReadOnlyList<DiagnosticGroup> Groups,
    IReadOnlyList<string> DefaultInclude,
    IReadOnlyList<string> PrivacyNotes);

/// <summary>诊断包生成结果。</summary>
public sealed record DiagnosticBundleResult(
    string Path,
    string FileName,
    long SizeBytes,
    string CreatedAt,
    IReadOnlyList<object> Files,
    IReadOnlyList<string> Redactions);

/// <summary>
/// 一键「诊断包 + 反馈」（SUG-3）：把版本、系统、脱敏配置、最近日志、错误记录、
/// 插件诊断、最近转换报告与体检结果打成一个可预览的 zip，方便用户反馈问题。
///
/// 安全约束：
/// - 只收集本机文件，不主动上传；
/// - 配置里的密钥字段一律替换为「已脱敏」占位，用户主目录替换为 ~；
/// - 生成前先通过 /diagnostics/preview 展示包含项与脱敏说明。
/// </summary>
public sealed class DiagnosticBundleService
{
    private const int MaxLogFiles = 3;
    private const int MaxLogLinesPerFile = 400;
    private const long MaxLogBytes = 2L * 1024 * 1024;
    private const int MaxOptimizationReports = 3;

    private static readonly Regex SecretPattern = new(
        "(?i)(\"([a-z0-9_\\-]*(api[_-]?key|token|secret|password|passwd|access[_-]?key)[a-z0-9_\\-]*)\"\\s*:\\s*\")([^\"]*)(\")",
        RegexOptions.Compiled);

    private static readonly string[] SecretKeyHints =
    {
        "apikey", "api_key", "token", "secret", "password", "passwd", "accesskey", "access_key"
    };

    private readonly IAppDirectoryProvider _appDirectoryProvider;
    private readonly IConfigService _configService;
    private readonly PluginManager _pluginManager;
    private readonly PreflightService _preflightService;
    private readonly ILogService _log;

    public DiagnosticBundleService(
        IAppDirectoryProvider appDirectoryProvider,
        IConfigService configService,
        PluginManager pluginManager,
        PreflightService preflightService,
        ILogService log)
    {
        _appDirectoryProvider = appDirectoryProvider;
        _configService = configService;
        _pluginManager = pluginManager;
        _preflightService = preflightService;
        _log = log;
    }

    public string OutputDirectory => Path.Combine(_appDirectoryProvider.GetAppDirectory(), "diagnostics");

    public DiagnosticPreview Preview()
    {
        var logDir = Path.Combine(_appDirectoryProvider.GetAppDirectory(), "logs");
        var logCount = SafeEnumerate(logDir, "*.log").Count();
        var reportCount = SafeEnumerate(Path.Combine(_appDirectoryProvider.GetAppDirectory(), "instance"), "deearthx-optimization-report.json").Count();

        var groups = new List<DiagnosticGroup>
        {
            new("system", "系统与版本信息", "操作系统、运行时、程序版本、进程路径、端口与运行时长", false, "约 1 KB"),
            new("config", "脱敏配置", "config.json 的副本；API Key / Token / 密码字段替换为 ***", true, "约 1–4 KB"),
            new("logs", "最近日志", $"最近 {MaxLogFiles} 个日志文件，每个最多 {MaxLogLinesPerFile} 行，总计不超过 2 MB", true, $"现有 {logCount} 个日志文件"),
            new("errors", "程序错误记录", "进程内错误环形缓冲（最近 100 条以内），便于定位崩溃/报错", true, "约 1–50 KB"),
            new("plugins", "插件诊断", "插件清单、状态、依赖与钩子指标摘要（不含插件源码与配置值）", false, "约 2–20 KB"),
            new("optimize", "最近转换报告", $"instance/ 下最近的 {MaxOptimizationReports} 份优化报告 JSON", true, $"现有 {reportCount} 份"),
            new("preflight", "环境体检结果", "与「开服前检查」相同的只读检查（不含网络探测）", false, "约 1 KB"),
        };

        var notes = new List<string>
        {
            "配置中的 API Key / Token / 密码字段会被替换为 ***（可在包内 config.redacted.json 自查）。",
            "用户主目录路径会替换为 ~，降低用户名泄漏风险；日志正文可能含整合包/模组名称，请自行确认后再分享。",
            "诊断包只保存在本机 diagnostics/ 目录，不会自动上传到任何服务器。",
        };

        return new DiagnosticPreview(
            _appDirectoryProvider.GetAppDirectory(),
            OutputDirectory,
            groups,
            groups.Select(g => g.Id).ToList(),
            notes);
    }

    public async Task<DiagnosticBundleResult> CreateAsync(IReadOnlyCollection<string>? include, CancellationToken ct = default)
    {
        var selected = new HashSet<string>(
            include is { Count: > 0 } ? include : new[] { "system", "config", "logs", "errors", "plugins", "optimize", "preflight" },
            StringComparer.OrdinalIgnoreCase);

        Directory.CreateDirectory(OutputDirectory);
        var createdAt = DateTimeOffset.Now;
        var stamp = createdAt.ToString("yyyyMMdd_HHmmss");
        var fileName = $"diagnostic_{stamp}.zip";
        var zipPath = Path.Combine(OutputDirectory, fileName);

        var files = new List<object>();
        var redactions = new List<string>();

        using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (selected.Contains("system"))
            {
                var json = BuildSystemInfo();
                AddText(zip, "system-info.json", json, files);
            }

            if (selected.Contains("config"))
            {
                var (redacted, count) = BuildRedactedConfig();
                AddText(zip, "config.redacted.json", redacted, files);
                redactions.Add($"配置字段脱敏 {count} 处（apiKey/token/secret/password 类）");
                redactions.Add("用户主目录路径已替换为 ~");
            }

            if (selected.Contains("logs"))
            {
                AddLogs(zip, files, ct);
            }

            if (selected.Contains("errors"))
            {
                var errors = ErrorRingBuffer.Snapshot(100);
                AddText(zip, "errors.json", JsonSerializer.Serialize(errors, DeEarthXJsonOptions.Default), files);
            }

            if (selected.Contains("plugins"))
            {
                try
                {
                    var diagnostics = await _pluginManager.GetDiagnosticsAsync(ct);
                    AddText(zip, "plugins.json", JsonSerializer.Serialize(diagnostics, DeEarthXJsonOptions.Default), files);
                }
                catch (Exception ex)
                {
                    AddText(zip, "plugins.error.txt", $"插件诊断收集失败: {ex.Message}", files);
                }
            }

            if (selected.Contains("optimize"))
            {
                AddOptimizationReports(zip, files);
            }

            if (selected.Contains("preflight"))
            {
                try
                {
                    var preflight = await _preflightService.CheckAsync(null, includeNetwork: false, ct);
                    AddText(zip, "preflight.json", JsonSerializer.Serialize(preflight, DeEarthXJsonOptions.Default), files);
                }
                catch (Exception ex)
                {
                    AddText(zip, "preflight.error.txt", $"环境体检失败: {ex.Message}", files);
                }
            }

            var manifest = new
            {
                createdAt = createdAt.ToString("o"),
                appVersion = GetAppVersion(),
                appDirectory = _appDirectoryProvider.GetAppDirectory().Replace(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "~"),
                include = selected.ToArray(),
                files,
                redactions,
            };
            AddText(zip, "manifest.json", JsonSerializer.Serialize(manifest, DeEarthXJsonOptions.Default), files, record: false);
        }

        var length = new FileInfo(zipPath).Length;
        _log.Info($"诊断包已生成: {zipPath} ({length} 字节, 分组 {string.Join(",", selected)})");
        return new DiagnosticBundleResult(zipPath, fileName, length, createdAt.ToString("o"), files, redactions);
    }

    public IReadOnlyList<object> ListBundles()
    {
        try
        {
            if (!Directory.Exists(OutputDirectory))
            {
                return Array.Empty<object>();
            }

            return Directory.GetFiles(OutputDirectory, "*.zip")
                .Select(p => new FileInfo(p))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(20)
                .Select(f => (object)new
                {
                    fileName = f.Name,
                    path = f.FullName,
                    sizeBytes = f.Length,
                    createdAt = f.LastWriteTimeUtc.ToString("o"),
                })
                .ToList();
        }
        catch
        {
            return Array.Empty<object>();
        }
    }

    private string BuildSystemInfo()
    {
        var entry = Assembly.GetEntryAssembly();
        var version = entry?
            .GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false)
            .OfType<AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion ?? "0.0.0";
        var config = _configService.Get();
        var info = new
        {
            appVersion = version,
            name = "DeEarthX.Core",
            processPath = Environment.ProcessPath ?? string.Empty,
            appDirectory = _appDirectoryProvider.GetAppDirectory(),
            os = Environment.OSVersion.ToString(),
            osDescription = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            runtimeVersion = Environment.Version.ToString(),
            machineName = Environment.MachineName,
            processorCount = Environment.ProcessorCount,
            workingSetMb = Environment.WorkingSet / 1024 / 1024,
            gcTotalMemoryMb = GC.GetTotalMemory(false) / 1024 / 1024,
            startedAt = DateTimeOffset.Now.Subtract(TimeSpan.FromMilliseconds(Environment.TickCount64)).ToString("o"),
            now = DateTimeOffset.Now.ToString("o"),
            host = config.Host,
            port = config.Port,
            javaPathConfigured = !string.IsNullOrWhiteSpace(config.JavaPath),
            mirror = new { bmclapi = config.Mirror.Bmclapi, mcimirror = config.Mirror.Mcimirror },
            filter = new { hashes = config.Filter.Hashes, dexpub = config.Filter.Dexpub, mixins = config.Filter.Mixins, modrinth = config.Filter.Modrinth },
        };
        return JsonSerializer.Serialize(info, new JsonSerializerOptions(DeEarthXJsonOptions.Default) { WriteIndented = true });
    }

    private (string Json, int Count) BuildRedactedConfig()
    {
        var config = _configService.Get();
        var json = JsonSerializer.Serialize(config, new JsonSerializerOptions(DeEarthXJsonOptions.Default) { WriteIndented = true });
        var node = JsonNode.Parse(json);
        var count = RedactNode(node);
        var text = node?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? json;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(home))
        {
            text = text.Replace(home, "~", StringComparison.Ordinal);
        }

        // 兜底：即使结构变化，带密钥字样的字符串值也统一打码。
        var before = text;
        text = SecretPattern.Replace(text, m => m.Groups[1].Value + "***已脱敏***" + m.Groups[5].Value);
        if (!ReferenceEquals(before, text) && count == 0)
        {
            count = 1;
        }

        return (text, count);
    }

    private static int RedactNode(JsonNode? node)
    {
        var count = 0;
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(kv => kv.Key).ToList())
                {
                    var value = obj[key];
                    if (SecretKeyHints.Any(h => key.Contains(h, StringComparison.OrdinalIgnoreCase)))
                    {
                        obj[key] = "***已脱敏***";
                        count++;
                    }
                    else
                    {
                        count += RedactNode(value);
                    }
                }

                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    count += RedactNode(item);
                }

                break;
        }

        return count;
    }

    private void AddLogs(ZipArchive zip, List<object> files, CancellationToken ct)
    {
        var logDir = Path.Combine(_appDirectoryProvider.GetAppDirectory(), "logs");
        if (!Directory.Exists(logDir))
        {
            AddText(zip, "logs/README.txt", "没有找到日志目录（logs/）。", files);
            return;
        }

        long total = 0;
        foreach (var path in Directory.GetFiles(logDir, "*.log")
                     .Select(p => new FileInfo(p))
                     .OrderByDescending(f => f.LastWriteTimeUtc)
                     .Take(MaxLogFiles))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var lines = File.ReadLines(path.FullName, Encoding.UTF8).TakeLast(MaxLogLinesPerFile).ToList();
                var text = string.Join('\n', lines);
                var bytes = Encoding.UTF8.GetByteCount(text);
                if (total + bytes > MaxLogBytes)
                {
                    text = text[..(int)Math.Min(text.Length, MaxLogBytes - total)] + "\n[诊断包体积上限，日志已截断]";
                }

                total += Encoding.UTF8.GetByteCount(text);
                AddText(zip, $"logs/{path.Name}", text, files);
            }
            catch (Exception ex)
            {
                AddText(zip, $"logs/{path.Name}.error.txt", $"读取日志失败: {ex.Message}", files);
            }
        }
    }

    private void AddOptimizationReports(ZipArchive zip, List<object> files)
    {
        var instanceDir = Path.Combine(_appDirectoryProvider.GetAppDirectory(), "instance");
        if (!Directory.Exists(instanceDir))
        {
            return;
        }

        var reports = Directory.GetFiles(instanceDir, "deearthx-optimization-report.json", SearchOption.AllDirectories)
            .Select(p => new FileInfo(p))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Take(MaxOptimizationReports);
        foreach (var report in reports)
        {
            try
            {
                var name = report.Directory?.Name ?? "unknown";
                var text = File.ReadAllText(report.FullName, Encoding.UTF8);
                AddText(zip, $"optimize-reports/{name}-{report.Name}", text, files);
            }
            catch
            {
                // 单份报告读失败不影响诊断包主体。
            }
        }
    }

    private static void AddText(ZipArchive zip, string entryName, string text, List<object> files, bool record = true)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(text);
        writer.Flush();
        if (record)
        {
            files.Add(new { name = entryName, bytes = Encoding.UTF8.GetByteCount(text) });
        }
    }

    private static IEnumerable<string> SafeEnumerate(string dir, string pattern)
    {
        try
        {
            return Directory.Exists(dir) ? Directory.GetFiles(dir, pattern, SearchOption.AllDirectories) : Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static string GetAppVersion()
    {
        var entry = Assembly.GetEntryAssembly();
        return entry?
            .GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false)
            .OfType<AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion ?? "0.0.0";
    }
}
