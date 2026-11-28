using System.Text.Json;
using DeEarthX.Core;
using DeEarthX.Core.Abstractions;

namespace DeEarthX.Dex;

/// <summary>一次转换的优化摘要（写入历史记录，便于「可解释报告」）。</summary>
public sealed class ConversionOptimizationSummary
{
    public bool Success { get; set; }
    public bool DryRun { get; set; }
    public int MemoryMb { get; set; }
    public bool HighMemoryProfile { get; set; }
    public int RemovedClientResources { get; set; }
    public int SanitizedSensitiveFiles { get; set; }
    public int GeneratedScripts { get; set; }
    public int RemovedRedundantFiles { get; set; }
    public List<string> Warnings { get; set; } = new();
    public List<string> Suggestions { get; set; } = new();
}

/// <summary>一条转换记录（SUG-2）。只存元数据与报告摘要，不复制服务端文件。</summary>
public sealed class ConversionRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string CreatedAt { get; set; } = DateTimeOffset.Now.ToString("o");
    public string SourceName { get; set; } = string.Empty;
    public long SourceSizeBytes { get; set; }
    public string Mode { get; set; } = "server";
    public string? Template { get; set; }
    public string Status { get; set; } = "running";
    public string? OutputPath { get; set; }
    public long DurationMs { get; set; }
    public string? Error { get; set; }
    public string? FinishedAt { get; set; }
    public ConversionOptimizationSummary? Optimization { get; set; }
}

/// <summary>
/// 转换记录存储：把每次制作的来源包、模式、模板、输出目录、状态、耗时与优化摘要
/// 落到 appDirectory/conversion-history.json（最多保留 100 条），供「记录」页面回看。
///
/// 设计约束：本地单文件 JSON、原子写入、只保存元数据；不复制服务端产物，不联网。
/// </summary>
public sealed class ConversionHistoryStore
{
    private const int MaxRecords = 100;
    private readonly IAppDirectoryProvider _appDirectoryProvider;
    private readonly ILogService _log;
    private readonly object _lock = new();

    public ConversionHistoryStore(IAppDirectoryProvider appDirectoryProvider, ILogService log)
    {
        _appDirectoryProvider = appDirectoryProvider;
        _log = log;
    }

    private string FilePath => Path.Combine(_appDirectoryProvider.GetAppDirectory(), "conversion-history.json");

    public string Start(string? sourceName, long sourceSizeBytes, string mode, string? template)
    {
        var record = new ConversionRecord
        {
            SourceName = sourceName ?? "unknown",
            SourceSizeBytes = sourceSizeBytes,
            Mode = mode,
            Template = string.IsNullOrWhiteSpace(template) ? null : template,
            Status = "running",
        };
        lock (_lock)
        {
            var records = LoadUnlocked();
            records.Insert(0, record);
            Trim(records);
            SaveUnlocked(records);
        }

        return record.Id;
    }

    public void Complete(string id, string outputPath, long durationMs, ConversionOptimizationSummary? optimization)
    {
        Update(id, record =>
        {
            record.Status = "success";
            record.OutputPath = outputPath;
            record.DurationMs = durationMs;
            record.Optimization = optimization;
            record.FinishedAt = DateTimeOffset.Now.ToString("o");
        });
    }

    public void Fail(string id, string error)
    {
        Update(id, record =>
        {
            record.Status = "failed";
            record.Error = error;
            record.FinishedAt = DateTimeOffset.Now.ToString("o");
        });
    }

    private void Update(string id, Action<ConversionRecord> mutate)
    {
        lock (_lock)
        {
            var records = LoadUnlocked();
            var record = records.FirstOrDefault(r => r.Id == id);
            if (record is null)
            {
                return;
            }

            mutate(record);
            SaveUnlocked(records);
        }
    }

    public IReadOnlyList<ConversionRecord> List(int limit = 50)
    {
        lock (_lock)
        {
            return LoadUnlocked().Take(Math.Clamp(limit, 1, MaxRecords)).ToList();
        }
    }

    public ConversionRecord? Get(string id)
    {
        lock (_lock)
        {
            return LoadUnlocked().FirstOrDefault(r => r.Id == id);
        }
    }

    public bool Delete(string id)
    {
        lock (_lock)
        {
            var records = LoadUnlocked();
            var removed = records.RemoveAll(r => r.Id == id) > 0;
            if (removed)
            {
                SaveUnlocked(records);
            }

            return removed;
        }
    }

    public int Clear()
    {
        lock (_lock)
        {
            var records = LoadUnlocked();
            var count = records.Count;
            SaveUnlocked(new List<ConversionRecord>());
            return count;
        }
    }

    private List<ConversionRecord> LoadUnlocked()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return new List<ConversionRecord>();
            }

            var json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<List<ConversionRecord>>(json, DeEarthXJsonOptions.Default)
                   ?? new List<ConversionRecord>();
        }
        catch (Exception ex)
        {
            _log.Warn($"读取转换记录失败，按空列表处理: {ex.Message}");
            return new List<ConversionRecord>();
        }
    }

    private void SaveUnlocked(List<ConversionRecord> records)
    {
        try
        {
            Trim(records);
            var json = JsonSerializer.Serialize(records, DeEarthXJsonOptions.Default);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            _log.Warn($"保存转换记录失败: {ex.Message}");
        }
    }

    private static void Trim(List<ConversionRecord> records)
    {
        while (records.Count > MaxRecords)
        {
            records.RemoveAt(records.Count - 1);
        }
    }
}
