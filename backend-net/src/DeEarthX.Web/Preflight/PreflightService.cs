using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using DeEarthX.Core.Abstractions;
using DeEarthX.Infrastructure.Java;

namespace DeEarthX.Web.Preflight;

/// <summary>一条开服前体检项。Level: pass / warn / block / skip。</summary>
public sealed record PreflightCheck(
    string Id,
    string Title,
    string Level,
    string Detail,
    string? Action = null);

/// <summary>体检汇总结果。Status: ok / warn / block。</summary>
public sealed record PreflightResult(
    string Status,
    string CheckedAt,
    int Pass,
    int Warn,
    int Block,
    int Skip,
    IReadOnlyList<PreflightCheck> Checks,
    string Summary);

/// <summary>
/// 开服前「环境体检」：在用户点击开始制作前，把分散在设置页/启动逻辑里的
/// 环境检查集中成一张清单（磁盘、Java、主程序端口、网络镜像、整合包完整性、内存）。
///
/// 设计原则（SUG-1）：
/// - 只读、不改用户数据；
/// - 区分「阻断」与「建议」，误报比漏报更伤信任；
/// - 每个可操作项都带一句 Action，告诉用户点哪里/改什么；
/// - 网络探测可关闭（用户离线/隐私敏感时不必触网）。
/// </summary>
public sealed class PreflightService
{
    private readonly IConfigService _configService;
    private readonly IJavaService _javaService;
    private readonly IAppDirectoryProvider _appDirectoryProvider;
    private readonly ILogService _log;

    private const long BlockFreeBytes = 1L * 1024 * 1024 * 1024;   // < 1 GB 阻断
    private const long WarnFreeBytes = 5L * 1024 * 1024 * 1024;    // < 5 GB 提醒
    private const long WarnAvailableMemory = 2L * 1024 * 1024 * 1024; // < 2 GB 可用内存提醒

    public PreflightService(
        IConfigService configService,
        IJavaService javaService,
        IAppDirectoryProvider appDirectoryProvider,
        ILogService log)
    {
        _configService = configService;
        _javaService = javaService;
        _appDirectoryProvider = appDirectoryProvider;
        _log = log;
    }

    public async Task<PreflightResult> CheckAsync(string? archivePath, bool includeNetwork, CancellationToken ct = default)
    {
        var checks = new List<PreflightCheck>();
        var config = _configService.Get();
        var dataDir = _appDirectoryProvider.GetAppDirectory();

        checks.Add(CheckDisk(dataDir));
        checks.Add(await CheckJavaAsync(config.JavaPath, ct));
        checks.Add(CheckBackendPort(config));
        checks.Add(CheckMemory());
        checks.Add(CheckArchive(archivePath));
        if (includeNetwork)
        {
            checks.Add(await CheckNetworkAsync(ct));
        }
        else
        {
            checks.Add(new PreflightCheck("network", "网络 / 镜像", "skip", "已按请求跳过网络探测", "需要时重新勾选「检查网络」"));
        }

        var pass = checks.Count(c => c.Level == "pass");
        var warn = checks.Count(c => c.Level == "warn");
        var block = checks.Count(c => c.Level == "block");
        var skip = checks.Count(c => c.Level == "skip");
        var status = block > 0 ? "block" : warn > 0 ? "warn" : "ok";
        var summary = status switch
        {
            "block" => $"发现 {block} 项阻断问题，修复后再开始制作（其余 {pass} 项通过）",
            "warn" => $"发现 {warn} 项提醒，建议处理；不影响继续制作",
            _ => "环境检查全部通过，可以开始制作",
        };

        _log.Info($"开服前体检: status={status}, pass={pass}, warn={warn}, block={block}, skip={skip}");
        return new PreflightResult(status, DateTimeOffset.UtcNow.ToString("o"), pass, warn, block, skip, checks, summary);
    }

    /// <summary>数据目录剩余磁盘空间。</summary>
    private static PreflightCheck CheckDisk(string dataDir)
    {
        try
        {
            Directory.CreateDirectory(dataDir);
            var drive = FindDrive(dataDir);
            if (drive is null)
            {
                return new PreflightCheck("disk", "磁盘空间", "warn", "无法确定数据目录所在磁盘", "请手动确认剩余空间");
            }

            var free = drive.AvailableFreeSpace;
            var detail = $"数据目录所在分区 {drive.RootDirectory.FullName} 剩余 {FormatBytes(free)}（共 {FormatBytes(drive.TotalSize)}）";
            if (free < BlockFreeBytes)
            {
                return new PreflightCheck("disk", "磁盘空间", "block", detail + "，不足以解压与下载服务端", "清理磁盘或把程序移到空间更大的分区");
            }

            if (free < WarnFreeBytes)
            {
                return new PreflightCheck("disk", "磁盘空间", "warn", detail + "，大型整合包可能不够", "建议先清理出 5 GB 以上空间");
            }

            return new PreflightCheck("disk", "磁盘空间", "pass", detail);
        }
        catch (Exception ex)
        {
            return new PreflightCheck("disk", "磁盘空间", "warn", $"磁盘检查失败：{ex.Message}", "请手动确认剩余空间");
        }
    }

    private static DriveInfo? FindDrive(string path)
    {
        var full = Path.GetFullPath(path);
        return DriveInfo.GetDrives()
            .Where(d => d.IsReady && full.StartsWith(d.RootDirectory.FullName, StringComparison.Ordinal))
            .OrderByDescending(d => d.RootDirectory.FullName.Length)
            .FirstOrDefault();
    }

    /// <summary>Java 是否可用；开服模式必需，故缺失记为阻断。</summary>
    private async Task<PreflightCheck> CheckJavaAsync(string? javaPath, CancellationToken ct)
    {
        try
        {
            var result = await _javaService.CheckJavaAsync(javaPath, ct);
            if (!result.Exists)
            {
                var detail = string.IsNullOrEmpty(result.Error) ? "未检测到 Java" : $"未检测到 Java：{result.Error}";
                return new PreflightCheck("java", "Java 运行环境", "block", detail,
                    "安装 Java 21+（或 17），然后在「设置 → 系统设置 → Java 路径」指定 javaw/java 可执行文件");
            }

            var version = (result.Version?.FullVersion ?? "未知版本").Trim('"');
            var vendor = result.Version?.Vendor?.Trim('"');
            var showVendor = !string.IsNullOrWhiteSpace(vendor) && !vendor.Equals("Unknown", StringComparison.OrdinalIgnoreCase);
            var detail2 = showVendor ? $"Java {version}（{vendor}）" : $"Java {version}";
            return new PreflightCheck("java", "Java 运行环境", "pass", detail2);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new PreflightCheck("java", "Java 运行环境", "warn", $"Java 检查失败：{ex.Message}", "可稍后在设置页重试检测");
        }
    }

    /// <summary>
    /// 主程序服务端口：本进程正在监听，重复绑定必然失败，因此这里改为
    /// 「回环访问 /version 是否可达」来验证端口与后端是否正常。
    /// </summary>
    private static PreflightCheck CheckBackendPort(DeEarthX.Core.Configuration.DeEarthXConfig config)
    {
        var port = config.Port ?? 37019;
        var host = string.IsNullOrWhiteSpace(config.Host) ? "localhost" : config.Host;
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            var body = client.GetStringAsync($"http://{host}:{port}/version").GetAwaiter().GetResult();
            if (body.Contains("DeEarthX.Core", StringComparison.Ordinal))
            {
                return new PreflightCheck("port", "主程序端口", "pass", $"端口 {port} 正常，后端版本握手成功");
            }

            return new PreflightCheck("port", "主程序端口", "warn", $"端口 {port} 有响应但不是 DeEarthX 后端",
                "关闭占用该端口的程序，或在 config.json 修改 port");
        }
        catch (Exception ex)
        {
            return new PreflightCheck("port", "主程序端口", "warn", $"端口 {port} 探测失败：{ex.Message}",
                "若界面功能异常，请重启应用；仍有问题检查端口占用");
        }
    }

    /// <summary>可用物理内存（不足时只提醒，不阻断）。</summary>
    private static PreflightCheck CheckMemory()
    {
        try
        {
            var available = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            if (available <= 0)
            {
                return new PreflightCheck("memory", "内存", "skip", "无法读取内存信息");
            }

            var detail = $"系统可用内存约 {FormatBytes(available)}";
            return available < WarnAvailableMemory
                ? new PreflightCheck("memory", "内存", "warn", detail + "，偏少", "关闭占内存的程序；大型整合包建议预留 4 GB 以上")
                : new PreflightCheck("memory", "内存", "pass", detail);
        }
        catch (Exception ex)
        {
            return new PreflightCheck("memory", "内存", "skip", $"内存检查失败：{ex.Message}");
        }
    }

    /// <summary>整合包完整性：存在性、扩展名、zip 结构、清单文件。</summary>
    private static PreflightCheck CheckArchive(string? archivePath)
    {
        if (string.IsNullOrWhiteSpace(archivePath))
        {
            return new PreflightCheck("archive", "整合包完整性", "skip", "尚未选择整合包", "选择 .zip / .mrpack 后可检查");
        }

        try
        {
            var path = archivePath.Trim();
            if (!File.Exists(path))
            {
                return new PreflightCheck("archive", "整合包完整性", "block", $"文件不存在：{path}", "重新选择整合包文件");
            }

            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext != ".zip" && ext != ".mrpack")
            {
                return new PreflightCheck("archive", "整合包完整性", "block", $"不支持的扩展名 {ext}", "仅支持 .zip（CurseForge/MCBBS）与 .mrpack（Modrinth）");
            }

            var size = new FileInfo(path).Length;
            if (size == 0)
            {
                return new PreflightCheck("archive", "整合包完整性", "block", "文件大小为 0，疑似下载不完整", "重新下载整合包");
            }

            using var zip = ZipFile.OpenRead(path);
            var names = zip.Entries.Select(e => e.FullName).ToList();
            var hasManifest = names.Any(n => n.Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
                              || names.Any(n => n.Equals("modrinth.index.json", StringComparison.OrdinalIgnoreCase));
            var modCount = names.Count(n => n.StartsWith("mods/", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));
            var detail = $"文件 {FormatBytes(size)}，{names.Count} 个条目，mods/ 下 {modCount} 个 .jar";
            if (!hasManifest)
            {
                return new PreflightCheck("archive", "整合包完整性", "warn",
                    detail + "，但未找到 manifest.json / modrinth.index.json",
                    "可能是普通整合包而非 CurseForge/Modrinth 格式；制作可能失败，建议确认来源");
            }

            return new PreflightCheck("archive", "整合包完整性", "pass", detail + "，清单文件正常");
        }
        catch (InvalidDataException)
        {
            return new PreflightCheck("archive", "整合包完整性", "block", "压缩包结构损坏或不是 zip", "重新下载整合包");
        }
        catch (Exception ex)
        {
            return new PreflightCheck("archive", "整合包完整性", "warn", $"检查失败：{ex.Message}", "可继续尝试制作，失败后再排查");
        }
    }

    /// <summary>下载链路可达性：BMCLAPI / Modrinth / Mojang 任一可达即算通过。</summary>
    private static async Task<PreflightCheck> CheckNetworkAsync(CancellationToken ct)
    {
        var targets = new (string Name, string Url)[]
        {
            ("BMCLAPI", "https://bmclapi2.bangbang93.com/"),
            ("Modrinth", "https://api.modrinth.com/v2/tag/game_version"),
            ("Mojang", "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json"),
        };

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DeEarthX-Preflight/1.0");

        var results = await Task.WhenAll(targets.Select(async t =>
        {
            try
            {
                using var response = await client.GetAsync(t.Url, HttpCompletionOption.ResponseHeadersRead, ct);
                return (t.Name, Ok: (int)response.StatusCode < 500);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return (t.Name, Ok: false);
            }
            catch
            {
                return (t.Name, Ok: false);
            }
        }));

        var ok = results.Where(r => r.Ok).Select(r => r.Name).ToList();
        var failed = results.Where(r => !r.Ok).Select(r => r.Name).ToList();
        if (failed.Count == 0)
        {
            return new PreflightCheck("network", "网络 / 镜像", "pass", "BMCLAPI / Modrinth / Mojang 均可访问");
        }

        if (ok.Count == 0)
        {
            return new PreflightCheck("network", "网络 / 镜像", "warn",
                "三个下载源均不可达，制作很可能在下载阶段失败",
                "检查网络/代理；或确认镜像开关（BMCLAPI / MCIMirror）已开启");
        }

        return new PreflightCheck("network", "网络 / 镜像", "warn",
            $"可达：{string.Join("、", ok)}；不可达：{string.Join("、", failed)}",
            "不可达的源会在制作时自动降级，若失败可切换镜像后重试");
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        var value = (double)bytes;
        var i = 0;
        while (value >= 1024 && i < units.Length - 1)
        {
            value /= 1024;
            i++;
        }

        return $"{value:0.##} {units[i]}";
    }
}
