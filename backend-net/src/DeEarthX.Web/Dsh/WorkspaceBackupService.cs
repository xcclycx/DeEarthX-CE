using System.Text.Json;
using System.Text.Json.Nodes;
using DeEarthX.Core.Abstractions;

namespace DeEarthX.Web.Dsh;

/// <summary>一条备份记录的清单。</summary>
public sealed class WorkspaceBackupManifest
{
    public string Id { get; set; } = string.Empty;

    /// <summary>auto = 打开 DSH 时自动备份；manual = 用户手动备份。</summary>
    public string Type { get; set; } = "auto";

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string Workspace { get; set; } = string.Empty;
    public int FileCount { get; set; }
    public long TotalBytes { get; set; }
    public int SkippedCount { get; set; }
    public string? Note { get; set; }

    /// <summary>相对上一条备份的变更：新增 / 修改 / 删除。</summary>
    public List<string> Added { get; set; } = new();
    public List<string> Modified { get; set; } = new();
    public List<string> Deleted { get; set; } = new();
    public List<string> Restored { get; set; } = new();
}

/// <summary>
/// 工作区备份：每次打开 DSH（AI 模式）自动快照当前工作目录，也支持用户手动备份；
/// 提供历史查看与恢复。
///
/// 存储布局：
///   &lt;应用数据目录&gt;/backups/&lt;id&gt;/manifest.json   清单（含与上一份的差异）
///   &lt;应用数据目录&gt;/backups/&lt;id&gt;/files/...        工作区文件快照
/// </summary>
public sealed class WorkspaceBackupService
{
    private const int MaxFiles = 20000;
    private const long MaxTotalBytes = 512L * 1024 * 1024;
    private const int KeepCount = 30;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    /// <summary>备份时跳过的目录（体积大且无配置意义）。</summary>
    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", ".gradle", ".idea", "logs", "crash-reports", "backups",
    };

    private readonly IAppDirectoryProvider _dirs;
    private readonly ILogService _log;
    private readonly object _gate = new();

    public WorkspaceBackupService(IAppDirectoryProvider dirs, ILogService log)
    {
        _dirs = dirs;
        _log = log;
    }

    private string BackupsRoot => Path.Combine(_dirs.GetAppDirectory(), "backups");

    // ───────────────────────────────────────────── 创建

    /// <summary>对指定工作区创建一份备份。</summary>
    public WorkspaceBackupManifest Create(string workspace, string type, string? note = null)
    {
        lock (_gate)
        {
            var root = BackupsRoot;
            Directory.CreateDirectory(root);

            var id = $"{DateTime.Now:yyyyMMdd-HHmmss}-{type}";
            var dir = Path.Combine(root, id);
            var suffix = 1;
            while (Directory.Exists(dir))
            {
                id = $"{DateTime.Now:yyyyMMdd-HHmmss}-{type}-{suffix++}";
                dir = Path.Combine(root, id);
            }
            Directory.CreateDirectory(dir);

            var filesDir = Path.Combine(dir, "files");
            Directory.CreateDirectory(filesDir);

            var manifest = new WorkspaceBackupManifest
            {
                Id = id,
                Type = type,
                CreatedAt = DateTime.UtcNow,
                Workspace = workspace,
                Note = note,
            };

            var index = new Dictionary<string, (long Size, DateTime Modified)>(StringComparer.OrdinalIgnoreCase);

            if (Directory.Exists(workspace))
            {
                foreach (var file in EnumerateFiles(workspace))
                {
                    if (manifest.FileCount >= MaxFiles || manifest.TotalBytes >= MaxTotalBytes)
                    {
                        manifest.SkippedCount++;
                        continue;
                    }

                    try
                    {
                        var info = new FileInfo(file);
                        var rel = Path.GetRelativePath(workspace, file);
                        var dest = Path.Combine(filesDir, rel);
                        var destDir = Path.GetDirectoryName(dest);
                        if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
                        File.Copy(file, dest, overwrite: true);

                        index[rel] = (info.Length, info.LastWriteTimeUtc);
                        manifest.FileCount++;
                        manifest.TotalBytes += info.Length;
                    }
                    catch (Exception ex)
                    {
                        manifest.SkippedCount++;
                        _log.Debug($"备份跳过文件 {file}: {ex.Message}");
                    }
                }
            }

            // 与上一条备份比较，得到新增 / 修改 / 删除
            var previous = LoadManifests().FirstOrDefault();
            if (previous is not null)
            {
                var previousIndex = LoadIndex(previous.Id);
                foreach (var (rel, meta) in index)
                {
                    if (!previousIndex.TryGetValue(rel, out var old))
                    {
                        manifest.Added.Add(rel);
                    }
                    else if (old.Size != meta.Size || old.Modified != meta.Modified)
                    {
                        manifest.Modified.Add(rel);
                    }
                }
                foreach (var rel in previousIndex.Keys)
                {
                    if (!index.ContainsKey(rel)) manifest.Deleted.Add(rel);
                }
            }
            else
            {
                manifest.Added.AddRange(index.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
            }

            WriteManifest(dir, manifest);
            WriteIndex(dir, index);

            Prune();
            _log.Info($"工作区备份完成 [{type}] {id}：{manifest.FileCount} 个文件，" +
                      $"新增 {manifest.Added.Count} / 修改 {manifest.Modified.Count} / 删除 {manifest.Deleted.Count}");

            return manifest;
        }
    }

    // ───────────────────────────────────────────── 查询

    public IReadOnlyList<WorkspaceBackupManifest> List(int limit = 100)
        => LoadManifests().Take(limit).ToList();

    public WorkspaceBackupManifest? Get(string id)
        => LoadManifests().FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

    // ───────────────────────────────────────────── 恢复

    /// <summary>把某份备份的文件写回工作区（记录恢复的文件列表）。</summary>
    public WorkspaceBackupManifest Restore(string id, string? workspaceOverride = null)
    {
        lock (_gate)
        {
            var root = BackupsRoot;
            var dir = Path.Combine(root, id);
            var manifest = ReadManifest(dir) ?? throw new InvalidOperationException("备份不存在");

            var workspace = string.IsNullOrWhiteSpace(workspaceOverride) ? manifest.Workspace : workspaceOverride!;
            if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace))
            {
                throw new InvalidOperationException($"工作区不存在：{workspace}");
            }

            var filesDir = Path.Combine(dir, "files");
            var restored = new List<string>();

            if (Directory.Exists(filesDir))
            {
                foreach (var file in Directory.EnumerateFiles(filesDir, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(filesDir, file);
                    var dest = Path.Combine(workspace, rel);
                    var destDir = Path.GetDirectoryName(dest);
                    if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
                    File.Copy(file, dest, overwrite: true);
                    restored.Add(rel);
                }
            }

            // 恢复动作本身生成一条新备份（type=restore），保留现场
            var restoreBackup = Create(workspace, "restore", $"从 {id} 恢复");
            restoreBackup.Restored = restored;
            WriteManifest(Path.Combine(root, restoreBackup.Id), restoreBackup);

            _log.Info($"工作区已从 {id} 恢复 {restored.Count} 个文件");
            return restoreBackup;
        }
    }

    // ───────────────────────────────────────────── 内部

    private IEnumerable<string> EnumerateFiles(string workspace)
    {
        var stack = new Stack<string>();
        stack.Push(workspace);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            IEnumerable<string> dirs;
            IEnumerable<string> files;
            try
            {
                dirs = Directory.EnumerateDirectories(current);
                files = Directory.EnumerateFiles(current);
            }
            catch
            {
                continue;
            }

            foreach (var file in files) yield return file;

            foreach (var sub in dirs)
            {
                var name = Path.GetFileName(sub);
                if (SkipDirs.Contains(name)) continue;
                stack.Push(sub);
            }
        }
    }

    private void WriteManifest(string dir, WorkspaceBackupManifest manifest)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "manifest.json"), JsonSerializer.Serialize(manifest, JsonOptions));
    }

    private void WriteIndex(string dir, Dictionary<string, (long Size, DateTime Modified)> index)
    {
        var node = new JsonObject();
        foreach (var (rel, meta) in index)
        {
            node[rel] = new JsonObject
            {
                ["size"] = meta.Size,
                ["modifiedTicks"] = meta.Modified.Ticks,
            };
        }
        File.WriteAllText(Path.Combine(dir, "index.json"), node.ToJsonString());
    }

    private Dictionary<string, (long Size, DateTime Modified)> LoadIndex(string id)
    {
        var result = new Dictionary<string, (long, DateTime)>(StringComparer.OrdinalIgnoreCase);
        var path = Path.Combine(BackupsRoot, id, "index.json");
        if (!File.Exists(path)) return result;

        try
        {
            var node = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            if (node is null) return result;
            foreach (var (rel, value) in node)
            {
                var size = value?["size"]?.GetValue<long>() ?? 0;
                var ticks = value?["modifiedTicks"]?.GetValue<long>() ?? 0;
                var modified = ticks > 0 ? new DateTime(ticks, DateTimeKind.Utc) : DateTime.MinValue;
                result[rel] = (size, modified);
            }
        }
        catch (Exception ex)
        {
            _log.Debug($"读取备份索引失败 {id}: {ex.Message}");
        }

        return result;
    }

    private WorkspaceBackupManifest? ReadManifest(string dir)
    {
        var path = Path.Combine(dir, "manifest.json");
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<WorkspaceBackupManifest>(File.ReadAllText(path), JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private List<WorkspaceBackupManifest> LoadManifests()
    {
        var result = new List<WorkspaceBackupManifest>();
        if (!Directory.Exists(BackupsRoot)) return result;

        foreach (var dir in Directory.EnumerateDirectories(BackupsRoot))
        {
            var manifest = ReadManifest(dir);
            if (manifest is not null) result.Add(manifest);
        }

        return result.OrderByDescending(m => m.CreatedAt).ToList();
    }

    /// <summary>只保留最近 N 条备份。</summary>
    private void Prune()
    {
        try
        {
            var manifests = LoadManifests();
            foreach (var old in manifests.Skip(KeepCount))
            {
                var dir = Path.Combine(BackupsRoot, old.Id);
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }
        catch (Exception ex)
        {
            _log.Debug($"清理旧备份失败: {ex.Message}");
        }
    }
}
