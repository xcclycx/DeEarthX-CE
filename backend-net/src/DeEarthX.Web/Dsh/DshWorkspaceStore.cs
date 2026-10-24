using System.Text.Json;
using System.Text.Json.Nodes;
using DeEarthX.Core.Abstractions;

namespace DeEarthX.Web.Dsh;

/// <summary>
/// 把「用户要操作的工作区」直接写入 DSH 的 workspace 存储（`$DSH_HOME/storages/workspace.json`），
/// 这样 DSH 侧边栏/新建会话用的就是该目录，而不是它自己的首次使用默认工作区。
///
/// DSH 的存储结构（v2）：
/// <code>
/// {
///   "unit":    { "name": "workspace", "version": 2 },
///   "global":  { "initialized": true, "defaultWorkspaceId": "&lt;uuid&gt;",
///                "workspaceIds": ["&lt;uuid&gt;"], "archivedSessionIds": [], "pinnedSessionIds": [] },
///   "tables":  { "workspaces": { "&lt;uuid&gt;": { path, title, sessionIds, createdAt, updatedAt } } }
/// }
/// </code>
/// </summary>
public sealed class DshWorkspaceStore
{
    private readonly ILogService _log;
    private readonly object _gate = new();

    public DshWorkspaceStore(ILogService log) => _log = log;

    private static string StoragePath(string dshHome) =>
        Path.Combine(dshHome, "storages", "workspace.json");

    /// <summary>
    /// 确保 DSH 的工作区列表包含该目录，并把它设为默认工作区。
    /// 返回 DSH 的工作区 id；失败时返回 null（不阻断启动）。
    /// </summary>
    public string? EnsureWorkspace(string dshHome, string workspacePath)
    {
        lock (_gate)
        {
            try
            {
                var canon = Canonicalize(workspacePath);
                if (!Directory.Exists(canon))
                {
                    _log.Debug($"工作区目录不存在，跳过写入 DSH: {canon}");
                    return null;
                }

                var file = StoragePath(dshHome);
                var dir = Path.GetDirectoryName(file);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                // 先把现有内容读成纯数据（绝不复用 JsonNode：复用会触发
                // "The node already has a parent."），再整体重建一个全新文档。
                var existingIds = new List<string>();
                var archived = new List<string>();
                var pinned = new List<string>();
                var entries = new List<(string Id, string Path, string Title, List<string> SessionIds, string CreatedAt)>();

                if (File.Exists(file))
                {
                    try
                    {
                        var parsed = JsonNode.Parse(File.ReadAllText(file));
                        var g = parsed?["global"];
                        ReadStrings(g?["workspaceIds"], existingIds);
                        ReadStrings(g?["archivedSessionIds"], archived);
                        ReadStrings(g?["pinnedSessionIds"], pinned);

                        if (parsed?["tables"]?["workspaces"] is JsonObject workspaces)
                        {
                            foreach (var (id, node) in workspaces)
                            {
                                if (node is not JsonObject rec) continue;
                                var sessionIds = new List<string>();
                                ReadStrings(rec["sessionIds"], sessionIds);
                                entries.Add((
                                    id,
                                    rec["path"]?.GetValue<string>() ?? string.Empty,
                                    rec["title"]?.GetValue<string>() ?? id,
                                    sessionIds,
                                    rec["createdAt"]?.GetValue<string>() ?? DateTimeOffset.UtcNow.ToString("O")));
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        _log.Debug($"DSH workspace.json 解析失败，将重建：{ex.Message}");
                    }
                }

                var existing = entries.FirstOrDefault(e => string.Equals(e.Path, canon, StringComparison.Ordinal));
                var workspaceId = string.IsNullOrEmpty(existing.Id) ? Guid.NewGuid().ToString() : existing.Id;
                var now = DateTimeOffset.UtcNow.ToString("O");
                var createdAt = string.IsNullOrEmpty(existing.Id) ? now : existing.CreatedAt;
                var sessionIdsNew = string.IsNullOrEmpty(existing.Id) ? new List<string>() : existing.SessionIds;
                var title = Path.GetFileName(canon) is { Length: > 0 } name ? name : canon;

                var workspacesJson = new JsonObject();
                foreach (var e in entries.Where(e => e.Id != workspaceId))
                {
                    workspacesJson[e.Id] = NewRecord(e.Path, e.Title, e.SessionIds, e.CreatedAt, e.CreatedAt);
                }
                workspacesJson[workspaceId] = NewRecord(canon, title, sessionIdsNew, createdAt, now);

                if (!existingIds.Contains(workspaceId)) existingIds.Add(workspaceId);
                if (!existingIds.Contains(workspaceId)) existingIds.Add(workspaceId);

                var root = new JsonObject
                {
                    ["unit"] = new JsonObject { ["name"] = "workspace", ["version"] = 2 },
                    ["global"] = new JsonObject
                    {
                        ["initialized"] = true,
                        ["defaultWorkspaceId"] = workspaceId, // 默认工作区 = 用户要操作的目录
                        ["workspaceIds"] = ToArray(existingIds),
                        ["archivedSessionIds"] = ToArray(archived),
                        ["pinnedSessionIds"] = ToArray(pinned),
                    },
                    ["tables"] = new JsonObject { ["workspaces"] = workspacesJson },
                };

                var json = root.ToJsonString(new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                });
                var temp = file + ".tmp";
                File.WriteAllText(temp, json);
                File.Move(temp, file, overwrite: true);

                _log.Info($"已把工作区写进 DSH：{canon}（workspaceId={workspaceId}）");
                return workspaceId;
            }
            catch (Exception ex)
            {
                _log.Error("写入 DSH 工作区存储失败", ex);
                return null;
            }
        }
    }

    private static JsonObject NewRecord(string path, string title, List<string> sessionIds, string createdAt, string updatedAt) => new()
    {
        ["path"] = path,
        ["title"] = title,
        ["sessionIds"] = ToArray(sessionIds),
        ["createdAt"] = createdAt,
        ["updatedAt"] = updatedAt,
    };

    private static void ReadStrings(JsonNode? node, List<string> target)
    {
        if (node is not JsonArray array) return;
        foreach (var item in array)
        {
            if (item?.GetValue<string>() is { } value && !string.IsNullOrEmpty(value)) target.Add(value);
        }
    }

    private static JsonArray ToArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values) array.Add(value);
        return array;
    }

    private static JsonObject NewRoot() => new()
    {
        ["unit"] = new JsonObject { ["name"] = "workspace", ["version"] = 2 },
        ["global"] = new JsonObject
        {
            ["initialized"] = true,
            ["workspaceIds"] = new JsonArray(),
            ["archivedSessionIds"] = new JsonArray(),
            ["pinnedSessionIds"] = new JsonArray(),
        },
        ["tables"] = new JsonObject { ["workspaces"] = new JsonObject() },
    };

    /// <summary>尽力做 realpath 规范化（解析符号链接后与 DSH 的路径唯一性判断一致）。</summary>
    private static string Canonicalize(string path)
    {
        var full = Path.GetFullPath(path);
        try
        {
            var info = new DirectoryInfo(full);
            var target = info.ResolveLinkTarget(returnFinalTarget: true);
            return target?.FullName ?? info.FullName;
        }
        catch
        {
            return full;
        }
    }
}
