using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using DeEarthX.Core.Abstractions;

namespace DeEarthX.Web.Dsh;

/// <summary>一条 DSH 历史会话摘要。</summary>
public sealed record DshSessionSummary(
    string Id,
    string Title,
    DateTime? UpdatedAt,
    string Source,
    string Path,
    string? Preview,
    string? Cwd = null);

/// <summary>
/// DSH 历史会话读取：DSH 未运行时也能看到历史（数据全在磁盘上，重启软件后依旧存在）。
///
/// DSH 实际落盘结构（实测）：
/// <list type="bullet">
///   <item><c>&lt;DSH_HOME&gt;/storages/session_projcache/sessions/session-&lt;uuid&gt;.json</c>
///         会话投影缓存，含 <c>identity.createdAt/cwd</c>、<c>rows.title.val</c>；</item>
///   <item><c>&lt;DSH_HOME&gt;/sessions/&lt;projectKey&gt;/session-&lt;uuid&gt;/session.v4.jsonl.zstd</c>
///         会话正文（zstd 压缩，读取时调用系统 <c>zstd</c> 解压）。</item>
/// </list>
/// </summary>
public sealed class DshHistory
{
    private readonly DshManager _manager;
    private readonly ILogService _log;

    public DshHistory(DshManager manager, ILogService log)
    {
        _manager = manager;
        _log = log;
    }

    public IReadOnlyList<DshSessionSummary> List(int limit = 50)
    {
        var home = _manager.ResolveHome();
        var results = new List<DshSessionSummary>();
        if (!Directory.Exists(home)) return results;

        try
        {
            CollectFromProjectionCache(home, results);
            CollectFromSessionDirs(home, results);
        }
        catch (Exception ex)
        {
            _log.Error("读取 DSH 历史失败", ex);
        }

        return results
            .GroupBy(r => r.Id)
            .Select(g => g.First())
            .OrderByDescending(r => r.UpdatedAt ?? DateTime.MinValue)
            .Take(limit)
            .ToList();
    }

    // ─────────────────────────────────────── 投影缓存（首选：有标题、时间、cwd）

    private void CollectFromProjectionCache(string home, List<DshSessionSummary> results)
    {
        var dir = Path.Combine(home, "storages", "session_projcache", "sessions");
        if (!Directory.Exists(dir)) return;

        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            try
            {
                var info = new FileInfo(file);
                var node = JsonNode.Parse(File.ReadAllText(file));
                var record = node?["record"];
                var identity = record?["identity"];
                var rows = record?["rows"];

                var id = Path.GetFileNameWithoutExtension(file);
                var title = rows?["title"]?["val"]?.GetValue<string>();
                var firstInput = rows?["titleInput"]?["val"]?["first"]?["text"]?.GetValue<string>();
                var cwd = identity?["cwd"]?.GetValue<string>();

                var createdAtMs = identity?["createdAt"]?.GetValue<long>() ?? 0;
                var updatedAt = createdAtMs > 0
                    ? DateTimeOffset.FromUnixTimeMilliseconds(createdAtMs).LocalDateTime
                    : info.LastWriteTime;

                var preview = string.IsNullOrWhiteSpace(firstInput) ? null : firstInput;

                results.Add(new DshSessionSummary(
                    id,
                    string.IsNullOrWhiteSpace(title) ? (preview ?? "（无标题会话）") : title!,
                    updatedAt,
                    "session-cache",
                    file,
                    Trim(preview, 160),
                    cwd));
            }
            catch (Exception ex)
            {
                _log.Debug($"解析 DSH 会话投影失败 {file}: {ex.Message}");
            }
        }
    }

    // ─────────────────────────────────────── 会话目录（兜底：只有时间）

    private void CollectFromSessionDirs(string home, List<DshSessionSummary> results)
    {
        var sessionsRoot = Path.Combine(home, "sessions");
        if (!Directory.Exists(sessionsRoot)) return;

        foreach (var projectDir in Directory.EnumerateDirectories(sessionsRoot))
        {
            foreach (var sessionDir in Directory.EnumerateDirectories(projectDir, "session-*"))
            {
                try
                {
                    var id = Path.GetFileName(sessionDir);
                    var info = new DirectoryInfo(sessionDir);
                    results.Add(new DshSessionSummary(
                        id,
                        "（历史会话）",
                        info.LastWriteTime,
                        "session-dir",
                        sessionDir,
                        null));
                }
                catch (Exception ex)
                {
                    _log.Debug($"扫描 DSH 会话目录失败 {sessionDir}: {ex.Message}");
                }
            }
        }
    }

    // ─────────────────────────────────────── 读取正文

    /// <summary>读取某个会话的原始内容（.json 缓存 / .jsonl / zstd 压缩正文 / 会话目录）。</summary>
    public string ReadSession(string path)
    {
        var home = Path.GetFullPath(_manager.ResolveHome());
        var full = Path.GetFullPath(path);

        if (!full.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !string.Equals(full, home, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("只允许读取 DSH 数据目录内的会话文件");
        }

        if (Directory.Exists(full))
        {
            var files = Directory.EnumerateFiles(full).Take(10).ToList();
            var builder = new StringBuilder();
            builder.AppendLine($"# 会话目录：{full}");
            foreach (var file in files)
            {
                builder.AppendLine($"- {Path.GetFileName(file)}（{new FileInfo(file).Length} 字节）");
            }

            var plain = files.FirstOrDefault(f => f.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase));
            if (plain is not null) builder.AppendLine().Append(ReadTextFile(plain));
            return Truncate(builder.ToString(), 400_000);
        }

        if (!File.Exists(full)) throw new InvalidOperationException("会话文件不存在");

        if (full.EndsWith(".zstd", StringComparison.OrdinalIgnoreCase))
        {
            return Truncate(DecompressZstd(full), 400_000);
        }

        return Truncate(ReadTextFile(full), 400_000);
    }

    private static string ReadTextFile(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>调用系统 zstd 解压（DSH 默认用 zstd 存会话正文）。</summary>
    private string DecompressZstd(string path)
    {
        foreach (var candidate in new[] { "zstd", "/usr/bin/zstd", "/usr/local/bin/zstd" })
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = candidate,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                psi.ArgumentList.Add("-dc");
                psi.ArgumentList.Add(path);

                using var process = Process.Start(psi);
                if (process is null) continue;

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var outputTask = process.StandardOutput.ReadToEndAsync(cts.Token);
                process.WaitForExit(20_000);
                var text = outputTask.GetAwaiter().GetResult();

                if (process.ExitCode == 0) return text;

                var error = process.StandardError.ReadToEnd();
                _log.Debug($"zstd 解压失败（{candidate}）: {error}");
            }
            catch (Exception ex)
            {
                _log.Debug($"调用 zstd 失败（{candidate}）: {ex.Message}");
            }
        }

        return "（该会话为 zstd 压缩格式，当前环境缺少 zstd，无法解压预览。可在 DSH 界面中打开该会话。）";
    }

    private static string? Trim(string? text, int max) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Length <= max ? text : text[..max] + "…";

    private static string Truncate(string text, int max) =>
        string.IsNullOrEmpty(text) ? text : text.Length <= max ? text : text[..max] + "\n…（内容过长已截断）";
}
