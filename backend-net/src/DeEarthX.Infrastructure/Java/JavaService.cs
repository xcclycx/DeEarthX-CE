using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using DeEarthX.Core;
using DeEarthX.Core.Abstractions;
using DeEarthX.Infrastructure.Process;

namespace DeEarthX.Infrastructure.Java;

public sealed record JavaVersion(int Major, int Minor, int Patch, string FullVersion, string Vendor);

public sealed record JavaCheckResult(bool Exists, JavaVersion? Version, string? Error);

public interface IJavaService
{
    Task<JavaCheckResult> CheckJavaAsync(string? javaPath = null, CancellationToken ct = default);

    Task<List<string>> DetectJavaPathsAsync(CancellationToken ct = default);
}

public sealed class JavaService : IJavaService
{
    private static readonly Regex VersionRegex = new("version \"(\\d+)(\\.(\\d+))?(\\.(\\d+))?", RegexOptions.Compiled);
    private static readonly Regex VendorRegex = new("(Java\\(TM\\)|OpenJDK).*Runtime Environment.*by (.*)", RegexOptions.Compiled);

    private readonly ILogService _log;
    private readonly IProcessService _processService;

    public JavaService(ILogService log, IProcessService processService)
    {
        _log = log;
        _processService = processService;
    }

    public async Task<JavaCheckResult> CheckJavaAsync(string? javaPath = null, CancellationToken ct = default)
    {
        var javaCmd = string.IsNullOrEmpty(javaPath) ? "java" : javaPath;
        try
        {
            var (exitCode, output) = await _processService.RunCaptureAsync($"{Quote(javaCmd)} -version", ct: ct).ConfigureAwait(false);

            // 命令都找不到（shell 返回 127 / Windows 找不到文件）时直接判定未安装，
            // 不伪装成“版本解析失败”。
            // Windows 在中文/其他语言下不会输出 "not found"，而是
            // «'java' 不是内部或外部命令…» / «系统找不到指定的文件» 等本地化文本，
            // 退出码也不一定是 9009（cmd 下常为 1），因此这里同时做文本与退出码判断。
            var notFoundText =
                output.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
                output.Contains("not recognized", StringComparison.OrdinalIgnoreCase) ||
                output.Contains("No such file", StringComparison.OrdinalIgnoreCase) ||
                output.Contains("不是内部或外部命令", StringComparison.Ordinal) ||
                output.Contains("系统找不到", StringComparison.Ordinal) ||
                output.Contains("is not recognized", StringComparison.OrdinalIgnoreCase) ||
                output.Contains("command not found", StringComparison.OrdinalIgnoreCase);

            if (exitCode == 127 || exitCode == 9009 || exitCode == 1 && notFoundText || notFoundText)
            {
                _log.Info("未检测到 Java（命令不存在）");
                return new JavaCheckResult(false, null, "Java not found");
            }

            if (exitCode != 0 && string.IsNullOrWhiteSpace(output))
            {
                _log.Error("Java 检查失败", new InvalidOperationException($"exit code {exitCode}"));
                return new JavaCheckResult(false, null, "Java not found");
            }

            _log.Debug($"Java version output: {output}");

            var versionMatch = VersionRegex.Match(output);
            var vendorMatch = VendorRegex.Match(output);

            if (!versionMatch.Success)
            {
                // 拿不到版本号且命令非 0 退出 → 当作未安装，而不是“存在但解析失败”。
                if (exitCode != 0)
                {
                    _log.Info("未检测到 Java（命令执行失败）");
                    return new JavaCheckResult(false, null, "Java not found");
                }

                return new JavaCheckResult(true, null, "解析 Java 版本失败");
            }

            var major = int.Parse(versionMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            var minor = versionMatch.Groups[3].Success ? int.Parse(versionMatch.Groups[3].Value, CultureInfo.InvariantCulture) : 0;
            var patch = versionMatch.Groups[5].Success ? int.Parse(versionMatch.Groups[5].Value, CultureInfo.InvariantCulture) : 0;
            var fullVersion = versionMatch.Value.Replace("version ", string.Empty);
            var vendor = vendorMatch.Success ? vendorMatch.Groups[2].Value.Trim() : "Unknown";

            var version = new JavaVersion(major, minor, patch, fullVersion, vendor);
            _log.Info($"检测到 Java: {JsonSerializer.Serialize(version)}");

            return new JavaCheckResult(true, version, null);
        }
        catch (Exception ex)
        {
            _log.Error("Java 检查异常", ex);
            return new JavaCheckResult(false, null, ex.Message);
        }
    }

    public async Task<List<string>> DetectJavaPathsAsync(CancellationToken ct = default)
    {
        var javaPaths = new List<string>();

        if (OperatingSystem.IsWindows())
        {
            DetectWindowsJava(javaPaths, ct);
        }
        else
        {
            DetectUnixJava(javaPaths, ct);
        }

        // PATH 查找：Windows 用 where，Unix 用 which。
        try
        {
            var lookup = OperatingSystem.IsWindows() ? "where java" : "which -a java 2>/dev/null || true";
            var (exitCode, pathOutput) = await _processService.RunCaptureAsync(lookup, ct: ct).ConfigureAwait(false);
            if (exitCode == 0 && !string.IsNullOrWhiteSpace(pathOutput))
            {
                foreach (var line in pathOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var trimmed = line.Trim();
                    if (!string.IsNullOrEmpty(trimmed) && !javaPaths.Contains(trimmed))
                    {
                        javaPaths.Add(trimmed);
                    }
                }
            }
        }
        catch
        {
            // PATH 查找失败不影响已扫描到的结果。
        }

        return javaPaths.Distinct().ToList();
    }

    /// <summary>Windows：扫描 Program Files 下常见 JDK 安装目录。</summary>
    private static void DetectWindowsJava(List<string> javaPaths, CancellationToken ct)
    {
        var basePaths = new[]
        {
            @"C:\Program Files\Java\",
            @"C:\Program Files (x86)\Java\",
            @"C:\Program Files\Eclipse Adoptium\",
            @"C:\Program Files\Eclipse Foundation\",
            @"C:\Program Files\Microsoft\",
            @"C:\Program Files\Amazon Corretto\",
            @"C:\Program Files\BellSoft\",
            @"C:\Program Files\Zulu\",
            @"C:\Program Files\Semeru\",
            @"C:\Program Files\Oracle\",
            @"C:\Program Files\RedHat\"
        };

        foreach (var basePath in basePaths)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!Directory.Exists(basePath))
                {
                    continue;
                }

                foreach (var version in Directory.EnumerateDirectories(basePath))
                {
                    var javaExe = Path.Combine(version, "bin", "java.exe");
                    if (File.Exists(javaExe))
                    {
                        javaPaths.Add(javaExe);
                    }
                }
            }
            catch
            {
                // 单个目录不可读时继续。
            }
        }
    }

    /// <summary>Linux/macOS：扫描常见 JDK 根目录 + JAVA_HOME + 包管理器安装位置。</summary>
    private static void DetectUnixJava(List<string> javaPaths, CancellationToken ct)
    {
        // 候选根目录：其下每个子目录被视为一个 JDK home（含 bin/java）。
        var roots = new List<string>
        {
            "/usr/lib/jvm",
            "/usr/java",
            "/opt/java",
            "/opt/jdk",
            "/opt/jdks",
            "/usr/local/java",
            "/usr/local/jdk",
            "/home/linuxbrew/.linuxbrew/opt",
        };

        // macOS：JDK 实际 home 在 <vm>/Contents/Home。
        if (OperatingSystem.IsMacOS())
        {
            roots.Add("/Library/Java/JavaVirtualMachines");
        }

        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(javaHome))
        {
            roots.Add(javaHome);
        }

        var userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(userHome))
        {
            roots.Add(Path.Combine(userHome, ".sdkman", "candidates", "java"));
            roots.Add(Path.Combine(userHome, ".jdks"));
            roots.Add(Path.Combine(userHome, ".local", "share", "jdks"));
        }

        foreach (var root in roots)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(root))
            {
                continue;
            }

            // JAVA_HOME 本身可能直接就是 JDK home。
            AddJavaIfExists(root, javaPaths, isMac: OperatingSystem.IsMacOS());

            try
            {
                foreach (var candidate in Directory.EnumerateDirectories(root))
                {
                    AddJavaIfExists(candidate, javaPaths, isMac: OperatingSystem.IsMacOS());
                }
            }
            catch
            {
                // 目录不可读时继续。
            }
        }
    }

    private static void AddJavaIfExists(string home, List<string> javaPaths, bool isMac)
    {
        // macOS 上 JDK home 在 Contents/Home。
        var baseDir = isMac && !home.EndsWith("Home", StringComparison.Ordinal)
            ? Path.Combine(home, "Contents", "Home")
            : home;

        var javaBin = Path.Combine(baseDir, "bin", "java");
        if (File.Exists(javaBin) && !javaPaths.Contains(javaBin))
        {
            javaPaths.Add(javaBin);
        }

        // 兜底：某些目录层级下 java 直接在 bin 下（如 /usr/lib/jvm/java-21-openjdk-amd64）。
        var altBin = Path.Combine(home, "bin", "java");
        if (File.Exists(altBin) && !javaPaths.Contains(altBin))
        {
            javaPaths.Add(altBin);
        }
    }

    private static string Quote(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }
        if (value.Contains(' ') && !value.StartsWith('"'))
        {
            return "\"" + value + "\"";
        }
        return value;
    }
}
