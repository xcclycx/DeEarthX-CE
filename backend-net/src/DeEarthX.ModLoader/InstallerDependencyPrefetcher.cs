using System.IO.Compression;
using System.Text;
using System.Text.Json;
using DeEarthX.Core.Abstractions;
using DeEarthX.Infrastructure.Downloads;
using DeEarthX.Infrastructure.Process;

namespace DeEarthX.ModLoader;

/// <summary>
/// Forge / NeoForge 官方安装器的 <c>--installServer</c> 阶段会绕过应用自身的镜像配置，
/// 直接联网从 <c>maven.neoforged.net</c> / <c>maven.minecraftforge.net</c> 下载
/// <c>install_profile.json</c> 里声明的依赖库。这两个域名在部分网络环境（例如国内）不可达，
/// 安装器只会打印一句 “There was an error during installation” 并以退出码 1 结束，
/// 用户侧表现为「服务端安装失败 Command failed with exit code 1」。
///
/// 这里在调用安装器之前，先把这些依赖用应用自己的镜像/下载服务预取到
/// <c>{ROOT}/libraries/</c>。安装器下载前会校验本地文件，命中且 SHA1 一致时直接跳过联网下载。
/// 预取失败不阻断安装：安装器仍会按原逻辑尝试自行下载。
/// </summary>
internal static class InstallerDependencyPrefetcher
{
    private const int MaxConcurrency = 8;
    private const string LibrariesDirName = "libraries";

    /// <summary>
    /// 读取安装器内嵌的 install_profile.json，并把其中带下载地址与 SHA1 的依赖预取到目标目录。
    /// </summary>
    public static async Task PrefetchAsync(
        string installerJarPath,
        string targetDir,
        IDownloadService downloadService,
        IConfigService configService,
        ILogService log,
        string loaderLabel,
        CancellationToken ct = default)
    {
        List<InstallProfileArtifact> artifacts;
        try
        {
            artifacts = ReadArtifacts(installerJarPath);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Warn($"{loaderLabel} 安装器依赖预取已跳过：无法解析 install_profile.json（{ex.Message}）");
            return;
        }

        if (artifacts.Count == 0)
        {
            log.Debug($"{loaderLabel} 安装器未声明可预取的依赖库，跳过预取");
            return;
        }

        var librariesDir = Path.GetFullPath(Path.Combine(targetDir, LibrariesDirName));
        var config = configService.Get();

        var items = new List<DownloadItem>(artifacts.Count);
        foreach (var artifact in artifacts)
        {
            ct.ThrowIfCancellationRequested();

            var url = artifact.Url;
            var mirrorUrl = MirrorResolver.ResolveMavenUrl(url, config);
            if (mirrorUrl != url)
            {
                url = mirrorUrl;
            }

            var filePath = ResolveSafeLocalPath(librariesDir, artifact.Path);
            if (filePath is null)
            {
                log.Warn($"{loaderLabel} 安装器依赖路径非法，已跳过: {artifact.Path}");
                continue;
            }

            items.Add(new DownloadItem(url, filePath, artifact.Sha1));
        }

        if (items.Count == 0)
        {
            return;
        }

        log.Info($"{loaderLabel} 安装器依赖预取: {items.Count} 个文件 -> {librariesDir}");

        var failed = 0;
        await Parallel.ForEachAsync(
            items,
            new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrency, CancellationToken = ct },
            async (item, token) =>
            {
                try
                {
                    await downloadService.DownloadFileAsync(item.Url, item.FilePath, item.ExpectedHash, ct: token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref failed);
                    log.Debug($"{loaderLabel} 安装器依赖预取失败（安装器会自行重试）: {item.Url} ({ex.Message})");
                }
            }).ConfigureAwait(false);

        if (failed > 0)
        {
            log.Warn($"{loaderLabel} 安装器依赖预取有 {failed}/{items.Count} 个文件失败，继续执行安装器（可能仍会联网下载）");
        }
        else
        {
            log.Info($"{loaderLabel} 安装器依赖预取完成: {items.Count} 个文件");
        }
    }

    private static List<InstallProfileArtifact> ReadArtifacts(string installerJarPath)
    {
        var result = new List<InstallProfileArtifact>();

        using var zip = ZipFile.OpenRead(installerJarPath);
        var entry = zip.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName, "install_profile.json", StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            return result;
        }

        using var stream = entry.Open();
        using var document = JsonDocument.Parse(stream);

        // 1.13+ 的安装器使用 spec 1 结构，依赖在顶层 libraries；更老的安装器结构不同，直接跳过。
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("libraries", out var libraries)
            || libraries.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var library in libraries.EnumerateArray())
        {
            if (library.ValueKind != JsonValueKind.Object
                || !library.TryGetProperty("downloads", out var downloads)
                || downloads.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            // downloads 下可能有 artifact / classifiers 等多个条目，凡是带 url+path 的都预取。
            foreach (var download in downloads.EnumerateObject())
            {
                var value = download.Value;
                if (value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var url = GetString(value, "url");
                var path = GetString(value, "path");
                if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                result.Add(new InstallProfileArtifact(url, path, GetString(value, "sha1")));
            }
        }

        return result;
    }

    private static string? GetString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;
    }

    /// <summary>
    /// 把安装器声明的相对路径解析到 libraries 目录内，拒绝绝对路径与 <c>..</c> 越界。
    /// </summary>
    private static string? ResolveSafeLocalPath(string librariesDir, string relativePath)
    {
        var normalized = relativePath.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(normalized))
        {
            return null;
        }

        var fullPath = Path.GetFullPath(Path.Combine(librariesDir, normalized));
        var prefix = librariesDir.EndsWith(Path.DirectorySeparatorChar)
            ? librariesDir
            : librariesDir + Path.DirectorySeparatorChar;

        return fullPath.StartsWith(prefix, StringComparison.Ordinal) ? fullPath : null;
    }

    private sealed record InstallProfileArtifact(string Url, string Path, string? Sha1);
}

/// <summary>
/// 安装器把真实错误写进 <c>&lt;installer&gt;.log</c>（控制台只有一句笼统的
/// “There was an error during installation”）。失败时读取日志末尾，给出可诊断的原因。
/// </summary>
internal static class InstallerFailureDiagnostics
{
    private const int TailBytes = 64 * 1024;

    public static string? TryReadLastError(string installerLogPath)
    {
        try
        {
            if (!File.Exists(installerLogPath))
            {
                return null;
            }

            using var stream = new FileStream(installerLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var length = (int)Math.Min(stream.Length, TailBytes);
            if (length <= 0)
            {
                return null;
            }

            stream.Seek(-length, SeekOrigin.End);
            var buffer = new byte[length];
            var read = stream.Read(buffer, 0, length);
            var text = Encoding.UTF8.GetString(buffer, 0, read);

            var lines = text.Split('\n');
            for (var i = lines.Length - 1; i >= 0; i--)
            {
                var line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith("at ", StringComparison.Ordinal) || line.StartsWith('\t'))
                {
                    continue;
                }

                return line.Length > 400 ? line[..400] : line;
            }
        }
        catch
        {
            // 读取诊断信息失败不影响主流程。
        }

        return null;
    }

    /// <summary>
    /// 执行安装器命令；失败时把安装器日志里的真实原因附加到异常消息中，方便前端展示。
    /// </summary>
    public static async Task RunInstallerAsync(
        IProcessService processService,
        string installCommand,
        string targetDir,
        string installerJarName,
        CancellationToken ct)
    {
        try
        {
            await processService.RunAsync(installCommand, targetDir, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException)
        {
            var detail = TryReadLastError(Path.Combine(targetDir, installerJarName + ".log"));
            if (string.IsNullOrEmpty(detail))
            {
                throw;
            }

            throw new InvalidOperationException($"{ex.Message}，安装器日志: {detail}", ex);
        }
    }
}
