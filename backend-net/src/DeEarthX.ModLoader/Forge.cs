using DeEarthX.Core.Abstractions;
using DeEarthX.Infrastructure.Downloads;
using DeEarthX.Infrastructure.Http;
using DeEarthX.Infrastructure.Process;

namespace DeEarthX.ModLoader;

public sealed class Forge : IXModLoader
{
    private const string MavenBase = "https://maven.minecraftforge.net";

    private readonly string _mcv;
    private readonly string _mlv;
    private readonly string _path;
    private readonly IDownloadService _downloadService;
    private readonly IDeEarthXHttpService _httpService;
    private readonly IProcessService _processService;
    private readonly ILogService _log;
    private readonly IConfigService _configService;

    public Forge(
        string mcv,
        string mlv,
        string path,
        IDownloadService downloadService,
        IDeEarthXHttpService httpService,
        IProcessService processService,
        ILogService log,
        IConfigService configService)
    {
        _mcv = mcv;
        _mlv = mlv;
        _path = path;
        _downloadService = downloadService;
        _httpService = httpService;
        _processService = processService;
        _log = log;
        _configService = configService;
    }

    public async Task SetupAsync(CancellationToken ct = default)
    {
        await InstallerAsync(ct).ConfigureAwait(false);

        var jarName = GetInstallerJarName();

        // 安装器自身不读取应用的镜像配置，会直接连 maven.minecraftforge.net 下载依赖；
        // 该域名在部分网络环境很慢或不可达，先按应用镜像预取依赖，避免安装器联网失败/长时间卡住。
        await InstallerDependencyPrefetcher.PrefetchAsync(
            Path.Combine(_path, jarName),
            _path,
            _downloadService,
            _configService,
            _log,
            "Forge",
            ct).ConfigureAwait(false);

        var installCmd = $"java -jar {jarName} --installServer";
        _log.Info($"Forge 执行安装: {installCmd}");
        await InstallerFailureDiagnostics.RunInstallerAsync(_processService, installCmd, _path, jarName, ct).ConfigureAwait(false);
    }

    public async Task InstallerAsync(CancellationToken ct = default)
    {
        var rawUrl = $"{MavenBase}/net/minecraftforge/forge/{_mcv}-{_mlv}/forge-{_mcv}-{_mlv}-installer.jar";
        var mirrorUrl = MirrorResolver.ResolveMavenUrl(rawUrl, _configService.Get());
        var filePath = Path.Combine(_path, GetInstallerJarName());

        if (mirrorUrl != rawUrl)
        {
            try
            {
                _log.Info($"下载 Forge installer (镜像): {mirrorUrl}");
                await _downloadService.DownloadFileAsync(mirrorUrl, filePath, ct: ct).ConfigureAwait(false);
                return;
            }
            catch (Exception ex)
            {
                _log.Warn($"镜像下载失败，回退到官方源: {ex.Message}");
            }
        }

        _log.Info($"下载 Forge installer: {rawUrl}");
        await _downloadService.DownloadFileAsync(rawUrl, filePath, ct: ct).ConfigureAwait(false);
    }

    private string GetInstallerJarName() => $"forge-{_mcv}-{_mlv}-installer.jar";
}
