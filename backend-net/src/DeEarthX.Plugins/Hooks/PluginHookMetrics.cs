using System.Collections.Concurrent;

namespace DeEarthX.Plugins;

/// <summary>
/// 插件钩子调用的累计计数（进程内、尽力而为）：
/// <para>用于诊断接口展示哪些插件的哪些钩子最常执行 / 最常失败，
/// 帮助用户判断插件是否真的参与了流水线，以及定位异常插件。
/// 采用非精确计数，避免在高频调用路径上引入锁竞争。</para>
/// </summary>
public sealed class PluginHookMetrics
{
    private readonly ConcurrentDictionary<string, Counter> _counters = new(StringComparer.Ordinal);

    private sealed class Counter
    {
        private long _succeeded;
        private long _failed;

        public long Succeeded => Interlocked.Read(ref _succeeded);
        public long Failed => Interlocked.Read(ref _failed);

        public void Succeed() => Interlocked.Increment(ref _succeeded);
        public void Fail() => Interlocked.Increment(ref _failed);
    }

    private static string Key(string pluginId, string hook) => $"{pluginId}/{hook}";

    public void RecordSuccess(string pluginId, string hook)
        => _counters.GetOrAdd(Key(pluginId, hook), _ => new Counter()).Succeed();

    public void RecordFailure(string pluginId, string hook)
        => _counters.GetOrAdd(Key(pluginId, hook), _ => new Counter()).Fail();

    public IReadOnlyList<HookInvocationStat> Snapshot()
    {
        var keys = new HashSet<string>(_counters.Keys, StringComparer.Ordinal);

        return keys
            .Select(k =>
            {
                var sep = k.LastIndexOf('/');
                var pluginId = sep >= 0 ? k[..sep] : k;
                var hook = sep >= 0 ? k[(sep + 1)..] : "";
                var counter = _counters[k];
                return new HookInvocationStat(pluginId, hook, counter.Succeeded, counter.Failed);
            })
            .OrderByDescending(s => s.Total)
            .ThenBy(s => s.PluginId, StringComparer.Ordinal)
            .ToList();
    }
}