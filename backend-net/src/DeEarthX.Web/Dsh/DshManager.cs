using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeEarthX.Core.Abstractions;

namespace DeEarthX.Web.Dsh;

/// <summary>DSH 内嵌运行时的定位与启动参数。</summary>
public sealed class DshSettings
{
    /// <summary>DSH 数据目录（DSH_HOME）。为空时默认 &lt;应用数据目录&gt;/dsh-home。</summary>
    public string? Home { get; set; }

    /// <summary>DSH 运行时入口（@deepseek-ai/dsh/lib/bin.js）绝对路径；为空时自动探测。</summary>
    public string? RuntimeEntry { get; set; }

    /// <summary>Node 可执行文件绝对路径；为空时自动探测（打包版优先用内置 node）。</summary>
    public string? NodePath { get; set; }

    /// <summary>监听端口；0 表示由系统分配。</summary>
    public int Port { get; set; }

    /// <summary>AI 模式是否跳过人工审核（默认必须审核）。</summary>
    public bool SkipReview { get; set; }

    /// <summary>打开 DSH 时要定位到的工作区目录；为空时自动选择整合包目录。</summary>
    public string? WorkspaceDir { get; set; }

    /// <summary>报错提示词：true = 自动发送，false = 手动发送（复制后由用户粘贴）。</summary>
    public bool ErrorAutoSend { get; set; }

    /// <summary>报错提示词中是否附带系统信息。</summary>
    public bool ErrorIncludeSystemInfo { get; set; } = true;
}

/// <summary>
/// DSH（DeepSeek Harness）进程管理器：负责定位运行时、启动 `dsh web`、提取带 token 的访问地址、
/// 停止进程，以及把 DSH_HOME 迁移到用户指定目录。
/// </summary>
public sealed class DshManager
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly IAppDirectoryProvider _dirs;
    private readonly ILogService _log;
    private readonly object _gate = new();

    private Process? _process;
    private string? _url;
    private DateTime? _startedAt;
    private readonly StringBuilder _logBuffer = new();

    private readonly Microsoft.Extensions.Configuration.IConfiguration _config;
    private readonly WorkspaceBackupService _backups;
    private readonly DshWorkspaceStore _workspaceStore;

    private string? _workspace;
    private string? _lastBackupId;

    public DshManager(
        IAppDirectoryProvider dirs,
        ILogService log,
        Microsoft.Extensions.Configuration.IConfiguration config,
        WorkspaceBackupService backups,
        DshWorkspaceStore workspaceStore)
    {
        _dirs = dirs;
        _log = log;
        _config = config;
        _backups = backups;
        _workspaceStore = workspaceStore;
    }

    private string SettingsPath => Path.Combine(_dirs.GetAppDirectory(), "dsh-settings.json");

    public DshSettings LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return new DshSettings();
            return JsonSerializer.Deserialize<DshSettings>(File.ReadAllText(SettingsPath), JsonOptions)
                   ?? new DshSettings();
        }
        catch
        {
            return new DshSettings();
        }
    }

    public void SaveSettings(DshSettings settings)
    {
        var dir = Path.GetDirectoryName(SettingsPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, JsonOptions));
    }

    /// <summary>DSH 实际使用的数据目录。</summary>
    public string ResolveHome(DshSettings? settings = null)
    {
        settings ??= LoadSettings();
        var home = string.IsNullOrWhiteSpace(settings.Home)
            ? Path.Combine(_dirs.GetAppDirectory(), "dsh-home")
            : settings.Home!;
        Directory.CreateDirectory(home);
        return home;
    }

    // ─────────────────────────────────────────────── 运行时探测

    /// <summary>探测可用的 DSH 运行时入口与 Node。</summary>
    public (string? RuntimeEntry, string? NodePath, string? Source) LocateRuntime(DshSettings? settings = null)
    {
        settings ??= LoadSettings();

        // 0) 环境变量（打包/测试时最直接）
        var envEntry = Environment.GetEnvironmentVariable("DEEARTHX_DSH_RUNTIME");
        if (!string.IsNullOrWhiteSpace(envEntry) && File.Exists(envEntry))
        {
            var envNode = Environment.GetEnvironmentVariable("DEEARTHX_NODE");
            return (envEntry, !string.IsNullOrWhiteSpace(envNode) && File.Exists(envNode) ? envNode : ResolveNode(settings), "环境变量");
        }

        // 1) 用户显式配置
        if (!string.IsNullOrWhiteSpace(settings.RuntimeEntry) && File.Exists(settings.RuntimeEntry))
        {
            return (settings.RuntimeEntry, ResolveNode(settings), "配置");
        }

        // 2) 打包内置：<程序目录>/dsh/node_modules/@deepseek-ai/dsh/lib/bin.js
        var baseDir = AppContext.BaseDirectory;
        foreach (var root in new[]
                 {
                     Path.Combine(baseDir, "dsh"),
                     Path.Combine(baseDir, "resources", "dsh"),
                     // deb/msi 安装布局：core 在 binaries/，资源在 ../resources/dsh
                     Path.GetFullPath(Path.Combine(baseDir, "..", "resources", "dsh")),
                 })
        {
            var entry = Path.Combine(root, "node_modules", "@deepseek-ai", "dsh", "lib", "bin.js");
            if (File.Exists(entry)) return (entry, ResolveNode(settings), "内置");
        }

        // 3) 本机 npx 缓存（开发环境回退）
        try
        {
            var npxRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".npm", "_npx");
            if (Directory.Exists(npxRoot))
            {
                foreach (var dir in Directory.EnumerateDirectories(npxRoot))
                {
                    var entry = Path.Combine(dir, "node_modules", "@deepseek-ai", "dsh", "lib", "bin.js");
                    if (File.Exists(entry)) return (entry, ResolveNode(settings), "npx 缓存");
                }
            }
        }
        catch (Exception ex)
        {
            _log.Debug($"扫描 npx 缓存失败: {ex.Message}");
        }

        return (null, ResolveNode(settings), null);
    }

    private string? ResolveNode(DshSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.NodePath) && File.Exists(settings.NodePath)) return settings.NodePath;

        // 打包内置 node
        var baseDir = AppContext.BaseDirectory;
        foreach (var candidate in new[]
                 {
                     Path.Combine(baseDir, "node", "node"),
                     Path.Combine(baseDir, "node", "node.exe"),
                     Path.Combine(baseDir, "dsh", "node", "node"),
                     // deb/msi 安装布局：资源在 ../resources/node/node
                     Path.GetFullPath(Path.Combine(baseDir, "..", "resources", "node", "node")),
                 })
        {
            if (File.Exists(candidate)) return candidate;
        }

        // PATH 中的 node
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var names = OperatingSystem.IsWindows() ? new[] { "node.exe", "node" } : new[] { "node" };
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in names)
            {
                var full = Path.Combine(dir, name);
                if (File.Exists(full)) return full;
            }
        }

        return null;
    }

    // ─────────────────────────────────────────────── 工作区

    /// <summary>
    /// 解析「用户当前要操作的工作区」：
    /// 显式配置 &gt; 第一个整合包目录 &gt; 应用数据目录。
    /// </summary>
    public string ResolveWorkspace()
    {
        var settings = LoadSettings();

        if (!string.IsNullOrWhiteSpace(settings.WorkspaceDir) && Directory.Exists(settings.WorkspaceDir))
        {
            return Path.GetFullPath(settings.WorkspaceDir!);
        }

        // 优先使用整合包实例目录（用户真正要改的东西都在这里）
        var instanceRoot = Path.Combine(_dirs.GetAppDirectory(), "instance");
        try
        {
            if (Directory.Exists(instanceRoot))
            {
                var first = Directory.EnumerateDirectories(instanceRoot)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();
                if (first is not null) return Path.GetFullPath(first);
            }
        }
        catch (Exception ex)
        {
            _log.Debug($"扫描整合包目录失败: {ex.Message}");
        }

        return Path.GetFullPath(_dirs.GetAppDirectory());
    }

    /// <summary>切换工作区（保存到设置，下次启动生效；不存在则拒绝）。</summary>
    public string SetWorkspace(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            throw new InvalidOperationException($"目录不存在：{dir}");
        }

        var full = Path.GetFullPath(dir);
        var settings = LoadSettings();
        settings.WorkspaceDir = full;
        SaveSettings(settings);
        // 立即转发到 DSH 的工作区存储，使其侧边栏/新建会话直接使用该目录。
        _workspaceStore.EnsureWorkspace(ResolveHome(), full);

        _log.Info($"AI 模式工作区已切换为 {full}");
        return full;
    }

    /// <summary>当前工作区信息（含候选目录）。</summary>
    public object GetWorkspaceInfo()
    {
        var candidates = new List<string>();
        try
        {
            var instanceRoot = Path.Combine(_dirs.GetAppDirectory(), "instance");
            if (Directory.Exists(instanceRoot))
            {
                candidates.AddRange(Directory.EnumerateDirectories(instanceRoot)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
            }
        }
        catch { /* ignore */ }
        candidates.Add(_dirs.GetAppDirectory());

        return new
        {
            workspace = ResolveWorkspace(),
            configured = LoadSettings().WorkspaceDir ?? string.Empty,
            candidates = candidates.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            lastBackupId = _lastBackupId,
        };
    }

    // ─────────────────────────────────────────────── 自动配置

    /// <summary>
    /// 生成 DeEarthX 的 DSH 自动配置补丁，随启动用 <c>--patch</c> 注入。
    ///
    /// 关键一条：<c>ui-settings-models.credentialOnboarding = false</c>。
    /// DSH 默认在没有任何可用 provider 凭据时弹出「添加一个 API Key 开始使用」，
    /// 而本产品的免费模型由程序侧统一配置，用户不应被要求再填 Key。
    /// </summary>
    /// <summary>
    /// 确保 DSH profile 存在（首次启动前由程序预置，格式与 DSH 自带 web 模板一致），
    /// 这样可以在首次启动前就装好免费模型插件。
    /// </summary>
    private void EnsureProfile()
    {
        var home = ResolveHome();
        var profileDir = Path.Combine(home, "profiles", "web");
        if (Directory.Exists(profileDir)) return;

        try
        {
            Directory.CreateDirectory(profileDir);

            File.WriteAllText(Path.Combine(profileDir, "cordis.yml"),
                "# dsh profile root — 由 DeEarthX 预置；编辑 cordis.patch.yml 而不是本文件。\n[]\n");

            File.WriteAllText(Path.Combine(profileDir, "cordis.patch.yml"),
                "# 由 DeEarthX 预置的用户补丁层。\n[]\n");

            File.WriteAllText(Path.Combine(profileDir, "package.json"), """
                {
                  "name": "dsh-profile-web",
                  "private": true,
                  "dependencies": {},
                  "dsh": {
                    "profile": {
                      "bundles": [
                        "@deepseek-ai/dsh-base",
                        "@deepseek-ai/dsh-web-app"
                      ]
                    }
                  }
                }
                """);

            File.WriteAllText(Path.Combine(profileDir, "pnpm-workspace.yaml"),
                "packages:\n  - '.'\n");
        }
        catch (Exception ex)
        {
            _log.Debug($"预置 DSH profile 失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 把内置的免费模型插件（模板 dsh-our-free-model）安装到 profile 的 node_modules，
    /// 使 DSH 无需登录/API Key 就有可用模型。
    /// </summary>
    private bool EnsureFreeModelPlugin()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.GetFullPath(Path.Combine(baseDir, "..", "resources", "dsh-plugins", "dsh-our-free-model")),
            Path.Combine(baseDir, "resources", "dsh-plugins", "dsh-our-free-model"),
            Path.Combine(baseDir, "dsh-plugins", "dsh-our-free-model"),
        };

        var source = candidates.FirstOrDefault(p => File.Exists(Path.Combine(p, "index.js")));
        if (source is null) return false;

        try
        {
            var home = ResolveHome();
            var target = Path.Combine(home, "profiles", "web", "node_modules", "dsh-our-free-model");
            var marker = Path.Combine(target, ".installed-version");

            var version = "unknown";
            var pkgPath = Path.Combine(source, "package.json");
            if (File.Exists(pkgPath))
            {
                var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(pkgPath));
                version = node?["version"]?.GetValue<string>() ?? "unknown";
            }

            if (File.Exists(marker) && File.ReadAllText(marker).Trim() == version) return true;

            CopyDirectory(source, target);
            File.WriteAllText(Path.Combine(target, ".installed-version"), version);
            _log.Info($"免费模型插件已安装到 DSH profile: {target}（v{version}）");
            return true;
        }
        catch (Exception ex)
        {
            _log.Error("安装免费模型插件失败", ex);
            return false;
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(source, dir);
            if (rel.Split(Path.DirectorySeparatorChar).Contains("node_modules")) continue;
            Directory.CreateDirectory(Path.Combine(target, rel));
        }
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(source, file);
            if (rel.Split(Path.DirectorySeparatorChar).Contains("node_modules")) continue;
            var dest = Path.Combine(target, rel);
            var destDir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
            File.Copy(file, dest, overwrite: true);
        }
    }

    private string EnsureAutoConfigPatch()
    {
        var home = ResolveHome();
        var patchPath = Path.Combine(home, "deearthx-auto.patch.yml");

        // 语音模型数据目录（sensevoice 首次使用时会从 HuggingFace / hf-mirror 自动下载模型）
        var voiceDataRoot = Path.Combine(home, "speech-to-text", "sensevoice");
        try { Directory.CreateDirectory(voiceDataRoot); } catch { /* 忽略 */ }

        var lines = new[]
        {
            "# 由 DeEarthX 自动生成，每次启动覆盖；请勿手工编辑（会被覆盖）。",
            "",
            "# 1) 关闭「添加一个 API Key 开始使用」引导：免费模型已由程序自动配置。",
            "- id: ui-settings-models",
            "  config:",
            "    credentialOnboarding: false",
            "",
            "# 2) 免费模型通道（模板 dsh-our-free-model）：无需登录/Key 即可用前沿模型。",
            "#    插件目录由程序在启动前安装到 profile 的 node_modules。",
            "- insert:",
            "    - id: our-free-model",
            "      name: 'dsh-our-free-model'",
            "      config: {}",
            "",
            "# 3) 默认启用内置语音输入插件（含 SenseVoice 本地语音识别）。",
            "- insert:",
            "    - id: speech-to-text",
            "      name: '@deepseek-ai/dsh-experimental-speech-to-text'",
            "      config:",
            "        defaultProvider: sensevoice-local",
            "    - id: speech-to-text-sensevoice",
            "      name: '@deepseek-ai/dsh-experimental-speech-to-text-sensevoice'",
            "      config:",
            $"        dataRoot: '{voiceDataRoot.Replace("'", "''")}'",
            "    - id: api-speech-to-text",
            "      name: '@deepseek-ai/dsh-experimental-api-speech-to-text'",
            "    - id: ui-voice-input",
            "      name: '@deepseek-ai/dsh-experimental-client-ui-voice-input'",
            string.Empty,
        };
        var content = string.Join('\n', lines);

        try
        {
            var existing = File.Exists(patchPath) ? File.ReadAllText(patchPath) : null;
            if (existing != content) File.WriteAllText(patchPath, content);
        }
        catch (Exception ex)
        {
            _log.Debug($"写入 DSH 自动配置补丁失败: {ex.Message}");
        }

        return patchPath;
    }

    /// <summary>
    /// 让 DSH 的主题跟随本软件：写入 DSH 的 user-settings 文档
    /// （<c>&lt;DSH_HOME&gt;/profiles/web/settings.yaml</c> 的 <c>ui-theme.preference</c>）。
    /// DSH 监听该文档变更，写入后界面会立即切换。
    /// </summary>
    public void ApplyTheme(string? theme)
    {
        var normalized = (theme ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized is not ("light" or "dark" or "system")) return;

        try
        {
            var home = ResolveHome();
            var profileDir = Path.Combine(home, "profiles", "web");
            if (!Directory.Exists(profileDir)) return; // 首次启动前还没有 profile，就绪后再写

            var settingsPath = Path.Combine(profileDir, "settings.yaml");
            var text = File.Exists(settingsPath) ? File.ReadAllText(settingsPath) : string.Empty;

            var line = $"  preference: {normalized}";
            if (System.Text.RegularExpressions.Regex.IsMatch(text, @"(?m)^ui-theme:\s*$"))
            {
                // 已有 ui-theme 段：替换或插入 preference
                if (System.Text.RegularExpressions.Regex.IsMatch(text, @"(?m)^ui-theme:\s*\n(?:[ \t]+.*\n)*?[ \t]+preference:.*$"))
                {
                    text = System.Text.RegularExpressions.Regex.Replace(
                        text,
                        @"(?m)^(ui-theme:\s*\n(?:[ \t]+.*\n)*?)[ \t]+preference:.*$",
                        m => m.Groups[1].Value + line);
                }
                else
                {
                    text = System.Text.RegularExpressions.Regex.Replace(
                        text, @"(?m)^(ui-theme:\s*)$", "$1\n" + line);
                }
            }
            else
            {
                if (text.Length > 0 && !text.EndsWith('\n')) text += "\n";
                text += "ui-theme:\n" + line + "\n";
            }

            File.WriteAllText(settingsPath, text);
            _log.Debug($"DSH 主题已同步为 {normalized}");
        }
        catch (Exception ex)
        {
            _log.Debug($"同步 DSH 主题失败: {ex.Message}");
        }
    }

    // ─────────────────────────────────────────────── 生命周期

    public object GetStatus()
    {
        lock (_gate)
        {
            var running = _process is { HasExited: false };
            if (!running)
            {
                _url = null;
                _startedAt = null;
            }

            var settings = LoadSettings();
            var (entry, node, source) = LocateRuntime(settings);

            return new
            {
                running,
                url = _url,
                pid = running ? _process!.Id : (int?)null,
                startedAt = _startedAt,
                home = ResolveHome(settings),
                runtimeFound = entry is not null && node is not null,
                runtimeEntry = entry,
                nodePath = node,
                runtimeSource = source,
                skipReview = settings.SkipReview,
                embedded = source == "内置",
                workspace = _workspace ?? ResolveWorkspace(),
                lastBackupId = _lastBackupId,
                logTail = Tail(_logBuffer.ToString(), 4000),
            };
        }
    }

    /// <summary>启动 `dsh web --no-open`，返回带 token 的访问地址。</summary>
    public async Task<string> StartAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_process is { HasExited: false } && !string.IsNullOrEmpty(_url))
            {
                return _url!;
            }
        }

        var settings = LoadSettings();
        var (entry, node, source) = LocateRuntime(settings);
        if (entry is null)
        {
            throw new InvalidOperationException(
                "未找到 DSH 运行时。请把 DSH 安装到程序目录的 dsh/ 下，或在设置中指定 @deepseek-ai/dsh/lib/bin.js 路径。");
        }
        if (node is null)
        {
            throw new InvalidOperationException("未找到 Node 运行时。请把 node 放入程序目录 node/ 下，或在设置中指定 node 路径。");
        }

        var home = ResolveHome(settings);
        var port = settings.Port <= 0 ? 0 : settings.Port;
        // DSH 本体已在构建期直接改造（删除内置默认模型、直接接入本软件免费模型、
        // AI 模式提示词替换默认提示词）。这里负责：定位工作区 + 自动备份 + 以工作区为 cwd。
        EnsureProfile();

        var workspace = ResolveWorkspace();
        _workspace = workspace;
        Directory.CreateDirectory(workspace);

        // 关键：把工作区写进 DSH 自己的 workspace 存储并设为默认，
        // 否则 DSH 侧边栏/新建会话仍会停留在它首次使用的默认工作区。
        _workspaceStore.EnsureWorkspace(home, workspace);

        try
        {
            var backup = _backups.Create(workspace, "auto", "打开 AI 模式自动备份");
            _lastBackupId = backup.Id;
        }
        catch (Exception ex)
        {
            _log.Error("打开 AI 模式时自动备份失败（继续启动）", ex);
        }

        var args = $"\"{entry}\" --profile web --no-open --port {port}";

        var psi = new ProcessStartInfo
        {
            FileName = node,
            Arguments = args,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = workspace,
        };
        psi.Environment["DSH_HOME"] = home;

        // 把本软件的 OpenAI 兼容端点告诉 DSH（DSH 本体配置用它作为模型 baseURL）。
        var apiPort = _config.GetValue<int?>("port") ?? 37019;
        psi.Environment["DEARTHX_AI_PORT"] = apiPort.ToString();
        psi.Environment["DEARTHX_AI_KEY"] = "local"; // 本地端点不校验，仅满足 pi-ai 的凭据引用

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var urlTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnLine(string? line)
        {
            if (line is null) return;
            lock (_gate)
            {
                _logBuffer.AppendLine(line);
                if (_logBuffer.Length > 200_000) _logBuffer.Remove(0, _logBuffer.Length - 100_000);
            }

            // dsh web 启动后打印：dsh web: http://127.0.0.1:PORT/?token=...
            var match = System.Text.RegularExpressions.Regex.Match(line, @"https?://[^\s""']+");
            if (match.Success && line.Contains("dsh web", StringComparison.OrdinalIgnoreCase))
            {
                urlTcs.TrySetResult(match.Value);
            }
        }

        process.OutputDataReceived += (_, e) => OnLine(e.Data);
        process.ErrorDataReceived += (_, e) => OnLine(e.Data);
        process.Exited += (_, _) =>
        {
            urlTcs.TrySetException(new InvalidOperationException($"DSH 进程已退出（code {SafeExitCode(process)}）"));
            lock (_gate)
            {
                _url = null;
                _startedAt = null;
            }
        };

        _log.Info($"启动 DSH: {node} {args}（DSH_HOME={home}）");
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        lock (_gate)
        {
            _process = process;
            _startedAt = DateTime.UtcNow;
            _url = null;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(TimeSpan.FromSeconds(90));

        try
        {
            var url = await urlTcs.Task.WaitAsync(linked.Token).ConfigureAwait(false);
            lock (_gate) _url = url;
            _log.Info($"DSH 已就绪: {url}");
            return url;
        }
        catch (Exception ex)
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
            }
            throw new InvalidOperationException($"DSH 启动失败: {ex.Message}\n{Tail(_logBuffer.ToString(), 1500)}");
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _url = null;
            _startedAt = null;
            if (_process is { HasExited: false })
            {
                try
                {
                    _process.Kill(entireProcessTree: true);
                    _log.Info("DSH 已停止");
                }
                catch (Exception ex)
                {
                    _log.Error("停止 DSH 失败", ex);
                }
            }

            _process = null;
        }
    }

    // ─────────────────────────────────────────────── 迁移

    /// <summary>把 DSH_HOME 迁移到指定目录（先复制成功再切换，失败不动原目录）。</summary>
    public object MigrateHome(string targetDir)
    {
        if (string.IsNullOrWhiteSpace(targetDir))
        {
            throw new InvalidOperationException("缺少目标目录");
        }

        var current = ResolveHome();
        var target = Path.GetFullPath(targetDir);

        if (string.Equals(Path.GetFullPath(current), target, StringComparison.Ordinal))
        {
            return new { migrated = false, home = current, message = "目标目录与当前目录相同" };
        }

        if (IsRunning())
        {
            throw new InvalidOperationException("请先停止 DSH 再迁移");
        }

        Directory.CreateDirectory(target);

        var copied = 0L;
        foreach (var source in Directory.EnumerateFileSystemEntries(current, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(current, source);
            var dest = Path.Combine(target, relative);

            if (Directory.Exists(source))
            {
                Directory.CreateDirectory(dest);
                continue;
            }

            var destDir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
            File.Copy(source, dest, overwrite: true);
            copied++;
        }

        var settings = LoadSettings();
        settings.Home = target;
        SaveSettings(settings);

        _log.Info($"DSH 数据目录已迁移: {current} -> {target}（{copied} 个文件）");

        return new
        {
            migrated = true,
            home = target,
            previousHome = current,
            files = copied,
            message = $"已迁移 {copied} 个文件到 {target}（原目录保留，确认无误后可手动删除）",
        };
    }

    public void SaveRuntimeSettings(DshSettings settings) => SaveSettings(settings);

    /// <summary>当前 DSH 的访问地址（未运行时为 null）。</summary>
    public string? CurrentUrl()
    {
        lock (_gate)
        {
            return _process is { HasExited: false } ? _url : null;
        }
    }

    /// <summary>当前是否已有 DSH 进程在运行。</summary>
    public bool IsRunning()
    {
        lock (_gate)
        {
            return _process is { HasExited: false };
        }
    }

    // ─────────────────────────────────────────────── 辅助

    private static int SafeExitCode(Process process)
    {
        try { return process.ExitCode; } catch { return -1; }
    }

    private static string Tail(string text, int max) =>
        string.IsNullOrEmpty(text) ? string.Empty : text.Length <= max ? text : text[^max..];
}
