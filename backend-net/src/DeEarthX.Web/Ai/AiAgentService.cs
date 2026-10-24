using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeEarthX.Core.Abstractions;
using DeEarthX.Web.Dsh;

namespace DeEarthX.Web.Ai;

public sealed record AiChatRequest(string Message, string? ErrorContext, string? InstanceId);

public sealed record AiChatResponse(
    string Reply,
    IReadOnlyList<AiProposal> Proposals,
    IReadOnlyList<string> Trace,
    string Provider,
    string Model);

/// <summary>
/// AI 模式代理：把用户诉求 + 服务端错误上下文交给模型，
/// 由模型在「只读查询」和「变更提案」之间循环，最终给出说明。
///
/// 关键约束：模型**不能**直接改文件或下载。它只能生成待审核提案，
/// 由用户在界面上逐条通过后，{@link AiProposalStore} 才真正落盘。
/// </summary>
public sealed class AiAgentService
{
    private readonly AiConfigStore _configStore;
    private readonly AiModelClient _client;
    private readonly AiModCatalog _mods;
    private readonly AiProposalStore _proposals;
    private readonly IAppDirectoryProvider _dirs;
    private readonly ILogService _log;
    private readonly DshManager _dsh;

    public AiAgentService(
        AiConfigStore configStore,
        AiModelClient client,
        AiModCatalog mods,
        AiProposalStore proposals,
        IAppDirectoryProvider dirs,
        ILogService log,
        DshManager dsh)
    {
        _configStore = configStore;
        _client = client;
        _mods = mods;
        _proposals = proposals;
        _dirs = dirs;
        _log = log;
        _dsh = dsh;
    }

    public async Task<AiChatResponse> ChatAsync(AiChatRequest request, CancellationToken ct)
    {
        var config = _configStore.Load();
        if (!config.Enabled)
        {
            throw new InvalidOperationException("AI 模式未启用，请先在设置中开启");
        }

        var messages = new List<AiChatMessage>
        {
            new("system", BuildSystemPrompt()),
        };

        if (!string.IsNullOrWhiteSpace(request.ErrorContext))
        {
            messages.Add(new AiChatMessage(
                "user",
                $"以下是程序刚刚产生的错误信息，请先分析它：\n```\n{Trim(request.ErrorContext!, 4000)}\n```"));
        }

        messages.Add(new AiChatMessage("user", request.Message));

        var created = new List<AiProposal>();
        var trace = new List<string>();
        var reply = string.Empty;
        var rounds = Math.Clamp(config.MaxRounds, 1, 12);

        for (var round = 1; round <= rounds; round++)
        {
            ct.ThrowIfCancellationRequested();
            var content = await _client.ChatAsync(config, messages, ct).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(content))
            {
                reply = "模型没有返回内容，请稍后重试。";
                break;
            }

            var parsed = TryParseActionPlan(content);
            if (parsed is null)
            {
                // 模型没按协议回 JSON，直接把原文当作回答。
                reply = content.Trim();
                trace.Add($"第 {round} 步：模型直接回答（未使用工具）");
                break;
            }

            var actions = parsed["actions"] as JsonArray;
            var roundReply = parsed["reply"]?.GetValue<string>() ?? string.Empty;
            var thought = parsed["thought"]?.GetValue<string>() ?? string.Empty;

            if (actions is null || actions.Count == 0)
            {
                reply = string.IsNullOrWhiteSpace(roundReply) ? content.Trim() : roundReply.Trim();
                if (!string.IsNullOrWhiteSpace(thought)) trace.Add($"思考：{Trim(thought, 200)}");
                break;
            }

            trace.Add($"第 {round} 步：{actions.Count} 个动作");

            var results = new JsonArray();
            foreach (var action in actions)
            {
                var tool = action?["tool"]?.GetValue<string>() ?? string.Empty;
                var args = action?["args"] as JsonObject ?? new JsonObject();

                try
                {
                    var (summary, payload) = await ExecuteToolAsync(tool, args, created, ct).ConfigureAwait(false);
                    trace.Add($"{tool} → {summary}");
                    results.Add(new JsonObject
                    {
                        ["tool"] = tool,
                        ["ok"] = true,
                        ["summary"] = summary,
                        ["data"] = payload,
                    });
                }
                catch (Exception ex)
                {
                    trace.Add($"{tool} → 失败：{ex.Message}");
                    results.Add(new JsonObject
                    {
                        ["tool"] = tool,
                        ["ok"] = false,
                        ["error"] = ex.Message,
                    });
                }
            }

            // 把模型这轮输出与工具结果一起回灌，让它在下一轮继续推理。
            messages.Add(new AiChatMessage("assistant", content));
            messages.Add(new AiChatMessage(
                "user",
                "工具执行结果如下（JSON）。请继续，或输出最终 reply：\n" +
                results.ToJsonString(new JsonSerializerOptions { WriteIndented = false })));

            reply = string.IsNullOrWhiteSpace(roundReply) ? reply : roundReply.Trim();
        }

        if (string.IsNullOrWhiteSpace(reply))
        {
            reply = created.Count > 0
                ? $"已生成 {created.Count} 条待审核变更，请在下方的审核列表中确认后才会真正生效。"
                : "已分析完成，但没有产生需要修改的内容。";
        }

        var provider = AiProviders.Normalize(config.Provider);
        _log.Info($"AI 模式完成：provider={provider}, model={AiProviders.ModelFor(config)}, proposals={created.Count}");

        return new AiChatResponse(reply, created, trace, provider, AiProviders.ModelFor(config));
    }

    // ────────────────────────────────────────────────────────── 工具执行

    private async Task<(string Summary, JsonNode? Data)> ExecuteToolAsync(
        string tool,
        JsonObject args,
        List<AiProposal> created,
        CancellationToken ct)
    {
        switch (tool)
        {
            case "query_mod":
            {
                var modId = args["modId"]?.GetValue<string>() ?? args["id"]?.GetValue<string>() ?? string.Empty;
                var modsDir = args["modsDir"]?.GetValue<string>();
                var result = await _mods.QueryAsync(modId, modsDir, ct).ConfigureAwait(false);

                var payload = new JsonObject
                {
                    ["exists"] = result.Exists,
                    ["modId"] = result.Query,
                    ["versions"] = new JsonArray(result.Versions.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray()),
                    ["localFiles"] = new JsonArray(result.LocalFiles.Select(f => (JsonNode)new JsonObject
                    {
                        ["fileName"] = f.FileName,
                        ["modId"] = f.ModId,
                        ["version"] = f.Version,
                        ["loader"] = f.Loader,
                    }).ToArray()),
                    ["galaxy"] = result.Galaxy is null ? null : new JsonObject
                    {
                        ["exists"] = result.Galaxy.Exists,
                        ["clientOk"] = result.Galaxy.ClientOk,
                        ["serverOk"] = result.Galaxy.ServerOk,
                        ["status"] = result.Galaxy.Status,
                    },
                    ["note"] = result.Note,
                };

                return (result.Note ?? (result.Exists ? "存在" : "不存在"), payload);
            }

            case "list_mods":
            {
                var modsDir = args["modsDir"]?.GetValue<string>();
                var local = _mods.ScanLocalMods(modsDir);
                var payload = new JsonArray(local.Select(m => (JsonNode)new JsonObject
                {
                    ["fileName"] = m.FileName,
                    ["modId"] = m.ModId,
                    ["version"] = m.Version,
                    ["loader"] = m.Loader,
                }).ToArray());

                return ($"共 {local.Count} 个本地模组", payload);
            }

            case "list_instances":
            {
                var instances = _mods.ListInstances();
                var payload = new JsonArray(instances.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray());
                return ($"共 {instances.Count} 个整合包实例", payload);
            }

            case "read_logs":
            {
                var lines = args["lines"]?.GetValue<int>() ?? 80;
                var text = ReadRecentLogs(Math.Clamp(lines, 10, 400));
                return ($"读取最近 {Math.Min(lines, 400)} 行日志", new JsonObject { ["content"] = text });
            }

            case "propose_file_write":
            {
                var path = args["path"]?.GetValue<string>() ?? throw new InvalidOperationException("缺少 path");
                var content = args["content"]?.GetValue<string>() ?? string.Empty;
                var reason = args["reason"]?.GetValue<string>() ?? string.Empty;
                var title = args["title"]?.GetValue<string>()
                            ?? $"修改 {Path.GetFileName(path)}";

                var proposal = _proposals.Add(new AiProposal
                {
                    Kind = AiProposalKinds.FileWrite,
                    Title = title,
                    Reason = reason,
                    Path = path,
                    Content = content,
                });
                created.Add(proposal);
                await MaybeAutoApproveAsync(proposal, ct).ConfigureAwait(false);

                return ($"已创建待审核提案 #{proposal.Id[..8]}（未生效）",
                    new JsonObject { ["proposalId"] = proposal.Id, ["requiresReview"] = true });
            }

            case "propose_mod_download":
            {
                var url = args["url"]?.GetValue<string>() ?? throw new InvalidOperationException("缺少 url");
                var fileName = args["fileName"]?.GetValue<string>();
                var reason = args["reason"]?.GetValue<string>() ?? string.Empty;
                var targetDir = args["targetDir"]?.GetValue<string>();
                var title = args["title"]?.GetValue<string>()
                            ?? $"下载模组 {fileName ?? Path.GetFileName(url)}";

                var proposal = _proposals.Add(new AiProposal
                {
                    Kind = AiProposalKinds.ModDownload,
                    Title = title,
                    Reason = reason,
                    Url = url,
                    FileName = fileName,
                    TargetDir = targetDir,
                });
                created.Add(proposal);
                await MaybeAutoApproveAsync(proposal, ct).ConfigureAwait(false);

                return ($"已创建待审核下载提案 #{proposal.Id[..8]}（未下载）",
                    new JsonObject { ["proposalId"] = proposal.Id, ["requiresReview"] = true });
            }

            default:
                throw new InvalidOperationException($"未知工具: {tool}");
        }
    }

    /// <summary>
    /// 用户显式关闭人工审核时（DSH 设置里的 skipReview），提案创建后立即执行。
    /// 默认关闭该开关，必须人工通过。
    /// </summary>
    private async Task MaybeAutoApproveAsync(AiProposal proposal, CancellationToken ct)
    {
        if (!_dsh.LoadSettings().SkipReview) return;
        _log.Info($"已关闭人工审核，自动应用提案: {proposal.Title}");
        await _proposals.ApproveAsync(proposal.Id, ct).ConfigureAwait(false);
    }

    /// <summary>读取最近日志（取 logs 目录里最新的 .log 文件尾部）。</summary>
    private string ReadRecentLogs(int lines)
    {
        try
        {
            var logsDir = Path.Combine(_dirs.GetAppDirectory(), "logs");
            if (!Directory.Exists(logsDir)) return "（暂无日志）";

            var newest = new DirectoryInfo(logsDir)
                .GetFiles("*.log")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault();

            if (newest is null) return "（暂无日志）";

            var all = File.ReadAllLines(newest.FullName);
            return string.Join('\n', all.TakeLast(lines));
        }
        catch (Exception ex)
        {
            return $"（读取日志失败：{ex.Message}）";
        }
    }

    // ────────────────────────────────────────────────────────── 提示词

    private static string BuildSystemPrompt() => """
        你是 DeEarthX-CE 的「AI 模式」助手，帮助用户排查 Minecraft 服务端/整合包问题，并在用户授权后修改配置、下载模组。

        ## 你拥有的工具（必须通过 JSON 动作调用，由后端执行）
        1. query_mod {"modId": "模组id", "modsDir": 可选} —— 查询某个模组是否存在、本地有哪些版本号、Galaxy 注册表是否收录。
        2. list_mods {"modsDir": 可选} —— 列出本地整合包里的模组及版本。
        3. list_instances {} —— 列出所有整合包实例目录。
        4. read_logs {"lines": 80} —— 读取最近的后端日志，用于定位报错。
        5. propose_file_write {"path": 绝对路径, "content": 新内容, "reason": 原因, "title": 标题} —— 创建一个「待审核」的文件修改提案。
        6. propose_mod_download {"url": 下载地址, "fileName": 文件名, "reason": 原因, "targetDir": 可选} —— 创建一个「待审核」的模组下载提案。

        ## 重要规则
        - 你对文件的所有修改、模组下载、新增文件，都只是**提案**；用户必须手动点击「通过」才会真正生效。绝不要声称已经修改成功。
        - 只能修改应用数据目录内的文件；路径必须是绝对路径。
        - 需要判断模组版本或是否存在时，先调用 query_mod / list_mods，不要凭记忆猜测。
        - 先读日志和模组清单定位问题，再提出最小必要的修改。

        ## 输出格式（严格要求）
        只输出一个 JSON 对象，不要输出额外文字或 Markdown 代码块：
        {"thought": "你的简短推理", "actions": [{"tool": "工具名", "args": {}}], "reply": "给用户的说明"}

        - 需要调用工具时，把动作放在 actions 里；后端会把执行结果回灌给你，你再继续。
        - 已经可以回答或不需要工具时，actions 给空数组 []，并在 reply 里写清结论与建议。
        """;

    /// <summary>从模型输出中提取 JSON 动作计划（容忍代码块围栏与前后缀文本）。</summary>
    private static JsonObject? TryParseActionPlan(string content)
    {
        var text = content.Trim();

        // 去掉 ```json ... ``` 围栏
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewline = text.IndexOf('\n');
            if (firstNewline > 0) text = text[(firstNewline + 1)..];
            if (text.EndsWith("```", StringComparison.Ordinal)) text = text[..^3];
            text = text.Trim();
        }

        try
        {
            var node = JsonNode.Parse(text) as JsonObject;
            if (node is not null) return node;
        }
        catch
        {
            // 继续尝试截取第一个完整对象
        }

        var start = text.IndexOf('{');
        if (start < 0) return null;
        var depth = 0;
        for (var i = start; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    var candidate = text[start..(i + 1)];
                    try
                    {
                        return JsonNode.Parse(candidate) as JsonObject;
                    }
                    catch
                    {
                        return null;
                    }
                }
            }
        }

        return null;
    }

    private static string Trim(string value, int max) =>
        string.IsNullOrEmpty(value) ? string.Empty : value.Length <= max ? value : value[..max] + "…";
}
