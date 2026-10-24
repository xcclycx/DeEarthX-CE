using System.Text.Json;
using DeEarthX.Core.Abstractions;

namespace DeEarthX.Web.Ai;

/// <summary>AI 提出的一个待审核变更。未审核前不会对磁盘做任何修改。</summary>
public sealed class AiProposal
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Kind { get; set; } = AiProposalKinds.FileWrite;
    public string Title { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string Status { get; set; } = AiProposalStatuses.Pending;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DecidedAt { get; set; }

    /// <summary>file_write：目标绝对路径。</summary>
    public string? Path { get; set; }

    /// <summary>file_write：新内容（审核界面可预览）。</summary>
    public string? Content { get; set; }

    /// <summary>mod_download：下载地址。</summary>
    public string? Url { get; set; }

    /// <summary>mod_download：保存文件名。</summary>
    public string? FileName { get; set; }

    /// <summary>mod_download：保存目录（为空时落到第一个整合包的 mods/）。</summary>
    public string? TargetDir { get; set; }

    /// <summary>执行失败时的原因。</summary>
    public string? Error { get; set; }

    /// <summary>实际写入/下载的大小（字节）。</summary>
    public long? AppliedBytes { get; set; }
}

public static class AiProposalKinds
{
    public const string FileWrite = "file_write";
    public const string ModDownload = "mod_download";
}

public static class AiProposalStatuses
{
    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Failed = "failed";
}

/// <summary>
/// AI 变更提案仓库：所有 AI 产生的文件修改 / 模组下载都先进入这里，
/// 只有用户点「通过」才真正落盘，点「拒绝」只改状态、不触碰磁盘。
/// </summary>
public sealed class AiProposalStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly IAppDirectoryProvider _dirs;
    private readonly ILogService _log;
    private readonly AiModCatalog _mods;
    private readonly object _gate = new();

    public AiProposalStore(IAppDirectoryProvider dirs, ILogService log, AiModCatalog mods)
    {
        _dirs = dirs;
        _log = log;
        _mods = mods;
    }

    private string FilePath => Path.Combine(_dirs.GetAppDirectory(), "ai-proposals.json");

    public List<AiProposal> Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(FilePath)) return new List<AiProposal>();
                var json = File.ReadAllText(FilePath);
                return JsonSerializer.Deserialize<List<AiProposal>>(json, JsonOptions) ?? new List<AiProposal>();
            }
            catch (Exception ex)
            {
                _log.Error("读取 AI 提案失败", ex);
                return new List<AiProposal>();
            }
        }
    }

    private void Save(List<AiProposal> items)
    {
        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(items, JsonOptions));
    }

    /// <summary>新增一条待审核提案。</summary>
    public AiProposal Add(AiProposal proposal)
    {
        lock (_gate)
        {
            var items = Load();
            items.Add(proposal);
            // 只保留最近 200 条，避免无限增长。
            if (items.Count > 200) items = items[^200..];
            Save(items);
            return proposal;
        }
    }

    /// <summary>拒绝：只改状态，绝不触碰磁盘。</summary>
    public AiProposal Reject(string id)
    {
        lock (_gate)
        {
            var items = Load();
            var item = items.FirstOrDefault(p => p.Id == id)
                       ?? throw new InvalidOperationException("提案不存在");
            if (item.Status != AiProposalStatuses.Pending)
            {
                throw new InvalidOperationException($"提案状态为 {item.Status}，不能重复处理");
            }

            item.Status = AiProposalStatuses.Rejected;
            item.DecidedAt = DateTime.UtcNow;
            Save(items);
            return item;
        }
    }

    /// <summary>通过并执行：这是唯一会真正写磁盘的入口。</summary>
    public async Task<AiProposal> ApproveAsync(string id, CancellationToken ct)
    {
        AiProposal item;
        lock (_gate)
        {
            var items = Load();
            item = items.FirstOrDefault(p => p.Id == id)
                   ?? throw new InvalidOperationException("提案不存在");
            if (item.Status != AiProposalStatuses.Pending)
            {
                throw new InvalidOperationException($"提案状态为 {item.Status}，不能重复处理");
            }

            // 先标记为已通过，再执行；失败回写 failed，避免重复点。
            item.Status = AiProposalStatuses.Approved;
            item.DecidedAt = DateTime.UtcNow;
            Save(items);
        }

        try
        {
            if (item.Kind == AiProposalKinds.FileWrite)
            {
                ApplyFileWrite(item);
            }
            else if (item.Kind == AiProposalKinds.ModDownload)
            {
                await ApplyModDownloadAsync(item, ct).ConfigureAwait(false);
            }
            else
            {
                throw new InvalidOperationException($"未知的提案类型: {item.Kind}");
            }
        }
        catch (Exception ex)
        {
            item.Status = AiProposalStatuses.Failed;
            item.Error = ex.Message;
            _log.Error($"应用 AI 提案失败: {item.Title}", ex);
        }

        lock (_gate)
        {
            var items = Load();
            var index = items.FindIndex(p => p.Id == item.Id);
            if (index >= 0) items[index] = item;
            Save(items);
        }

        return item;
    }

    // ────────────────────────────────────────────────── 执行：写文件

    private void ApplyFileWrite(AiProposal item)
    {
        if (string.IsNullOrWhiteSpace(item.Path))
        {
            throw new InvalidOperationException("提案缺少目标路径");
        }

        var fullPath = EnsureAllowedPath(item.Path!);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        // 覆盖前留一份 .bak，便于用户回滚。
        if (File.Exists(fullPath))
        {
            var backup = fullPath + $".ai-{DateTime.UtcNow:yyyyMMddHHmmss}.bak";
            File.Copy(fullPath, backup, overwrite: true);
            _log.Info($"AI 提案已备份原文件: {backup}");
        }

        File.WriteAllText(fullPath, item.Content ?? string.Empty);
        item.AppliedBytes = System.Text.Encoding.UTF8.GetByteCount(item.Content ?? string.Empty);
        _log.Info($"AI 提案已写入文件: {fullPath}（{item.AppliedBytes} 字节）");
    }

    // ────────────────────────────────────────────────── 执行：下载模组

    private async Task ApplyModDownloadAsync(AiProposal item, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(item.Url))
        {
            throw new InvalidOperationException("提案缺少下载地址");
        }

        if (!Uri.TryCreate(item.Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("下载地址必须是 http(s) URL");
        }

        var targetDir = string.IsNullOrWhiteSpace(item.TargetDir)
            ? DefaultModsDir()
            : EnsureAllowedPath(item.TargetDir!);

        Directory.CreateDirectory(targetDir);
        var fileName = SafeFileName(item.FileName, uri);
        var targetPath = Path.Combine(targetDir, fileName);

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DeEarthX-AiMode/1.0");

        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"下载失败 HTTP {(int)response.StatusCode}");
        }

        await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var target = File.Create(targetPath))
        {
            await source.CopyToAsync(target, ct).ConfigureAwait(false);
        }

        item.AppliedBytes = new FileInfo(targetPath).Length;
        _log.Info($"AI 提案已下载模组: {targetPath}（{item.AppliedBytes} 字节）");
    }

    // ────────────────────────────────────────────────── 路径安全

    /// <summary>允许写入的范围：应用数据目录（含 instance / mods / 日志）。</summary>
    private string EnsureAllowedPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetFullPath(_dirs.GetAppDirectory());

        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !string.Equals(full, root, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"出于安全考虑，AI 只能修改应用数据目录内的文件：{root}");
        }

        return full;
    }

    private string DefaultModsDir()
    {
        var instances = _mods.ListInstances();
        if (instances.Count > 0)
        {
            return Path.Combine(instances[0], "mods");
        }

        return Path.Combine(_dirs.GetAppDirectory(), "instance", "default", "mods");
    }

    private static string SafeFileName(string? requested, Uri uri)
    {
        var name = string.IsNullOrWhiteSpace(requested)
            ? Path.GetFileName(uri.LocalPath)
            : Path.GetFileName(requested);

        if (string.IsNullOrWhiteSpace(name)) name = "download.jar";
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name;
    }
}
