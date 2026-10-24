using System.Collections.Concurrent;
using DeEarthX.Core;
using DeEarthX.Core.Abstractions;

namespace DeEarthX.Plugins;

/// <summary>
/// 宿主与插件之间、插件与插件之间的解耦通信通道。
/// 发布方不关心订阅者是否存在；订阅者按注册顺序被依次调用。
/// </summary>
public interface IPluginEventBus
{
    /// <summary>
    /// 注册一个处理器，返回的 <see cref="IDisposable"/> 用于退订。
    /// <c>topic</c> 支持 <c>plugin.*</c>、<c>*.changed</c>、<c>*</c> 三种通配（见 <see cref="PluginEventBus"/>）。
    /// </summary>
    IDisposable Subscribe(string topic, PluginEventHandler handler, int priority = 0);

    /// <summary>是否已有订阅者（含通配订阅）。</summary>
    bool HasSubscribers(string topic);

    /// <summary>按优先级顺序同步派发，单个处理器异常不会中断其余处理器。</summary>
    Task PublishAsync(string topic, PluginEventArgs args, CancellationToken ct = default);
}

public delegate Task PluginEventHandler(PluginEventArgs args, CancellationToken ct);

public sealed class PluginEventArgs
{
    /// <summary>宿主发布的载荷；由发布方拥有，处理器只读。</summary>
    public object? Payload { get; init; }

    /// <summary>透传给插件的元数据（键值均为可序列化标量）。</summary>
    public IDictionary<string, object?> Meta { get; init; } = new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>
    /// 可变的返回值槽：多个处理器可以依次改写它，形成“链式”扩展点
    /// （例如过滤策略返回 <c>filter = true</c>）。
    /// </summary>
    public IDictionary<string, object?> Result { get; } = new Dictionary<string, object?>(StringComparer.Ordinal);

    public bool Handled { get; set; }

    public string? Error { get; set; }
}

public sealed class PluginEventBus : IPluginEventBus
{
    private readonly ConcurrentDictionary<string, List<Registration>> _handlers = new(StringComparer.Ordinal);
    private readonly ILogService _log;

    public PluginEventBus(ILogService log) => _log = log;

    public IDisposable Subscribe(string topic, PluginEventHandler handler, int priority = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);
        ArgumentNullException.ThrowIfNull(handler);

        var registration = new Registration(handler, priority, Guid.NewGuid());
        var list = _handlers.GetOrAdd(topic, _ => new List<Registration>());

        lock (list)
        {
            list.Add(registration);
            list.Sort(static (a, b) => b.Priority.CompareTo(a.Priority));
        }

        return new Subscription(() =>
        {
            if (_handlers.TryGetValue(topic, out var current))
            {
                lock (current)
                {
                    current.RemoveAll(r => r.Token == registration.Token);
                    // 清理空列表，避免通配派发阶段不必要地枚举。
                    if (current.Count == 0)
                    {
                        _handlers.TryRemove(topic, out _);
                    }
                }
            }
        });
    }

    public bool HasSubscribers(string topic)
    {
        foreach (var (pattern, list) in _handlers)
        {
            if (IsMatch(pattern, topic) && list.Count > 0)
            {
                return true;
            }
        }
        return false;
    }

    public async Task PublishAsync(string topic, PluginEventArgs args, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(topic) || _handlers.IsEmpty)
        {
            return;
        }

        // 先收集匹配的处理器快照，再按 (优先级降序, 精确订阅优先) 排序执行。
        var matched = new List<(Registration Registration, bool Exact)>();
        foreach (var (pattern, list) in _handlers)
        {
            if (!IsMatch(pattern, topic)) continue;

            Registration[] snapshot;
            lock (list)
            {
                snapshot = list.ToArray();
            }

            foreach (var r in snapshot)
            {
                matched.Add((r, string.Equals(pattern, topic, StringComparison.Ordinal)));
            }
        }

        if (matched.Count == 0) return;

        foreach (var (registration, _) in matched
                     .OrderByDescending(m => m.Registration.Priority)
                     .ThenByDescending(m => m.Exact))
        {
            if (ct.IsCancellationRequested) return;

            try
            {
                await registration.Handler(args, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // 单个插件出错不能拖垮整条发布链。
                _log.Error($"插件事件处理器异常: {topic}", ex);
                args.Error ??= ex.Message;
            }
        }
    }

    /// <summary>
    /// 主题匹配：支持精确匹配与 <c>*</c> 单段通配、<c>**</c> 多段通配、以及结尾 <c>*</c> 匹配任意后缀。
    /// 例如 <c>plugin.*</c> 匹配 <c>plugin.installed</c>。
    /// </summary>
    private static bool IsMatch(string pattern, string topic)
    {
        if (pattern == topic) return true;
        if (pattern == "*" || pattern == "**") return true;
        if (pattern.EndsWith(".*", StringComparison.Ordinal) && topic.StartsWith(pattern.AsSpan(0, pattern.Length - 2), StringComparison.Ordinal))
        {
            return true;
        }

        return FastWildcard(pattern, topic);
    }

    /// <summary>简单 <c>*</c>/<c>?</c> 通配匹配，避免复杂正则的性能开销。</summary>
    private static bool FastWildcard(string pattern, string value)
    {
        if (pattern.IndexOf('*') < 0 && pattern.IndexOf('?') < 0) return false;

        var p = 0;
        var v = 0;
        var star = -1;
        var mark = -1;

        while (v < value.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || pattern[p] == value[v]))
            {
                p++;
                v++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = v;
            }
            else if (star >= 0)
            {
                p = star + 1;
                v = ++mark;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }

    private sealed record Registration(PluginEventHandler Handler, int Priority, Guid Token);

    private sealed class Subscription : IDisposable
    {
        private Action? _dispose;

        public Subscription(Action dispose) => _dispose = dispose;

        public void Dispose()
        {
            Interlocked.Exchange(ref _dispose, null)?.Invoke();
        }
    }
}
