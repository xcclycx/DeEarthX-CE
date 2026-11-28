using System.Text.Json;
using DeEarthX.Core;
using DeEarthX.Core.Abstractions;
using DeEarthX.Core.Configuration;

namespace DeEarthX.Infrastructure;

public sealed class ConfigService : IConfigService
{
    private readonly IAppDirectoryProvider _appDirectoryProvider;
    private readonly ILogService _log;
    private readonly object _lock = new();
    private DeEarthXConfig? _cache;

    public ConfigService(IAppDirectoryProvider appDirectoryProvider, ILogService log)
    {
        _appDirectoryProvider = appDirectoryProvider;
        _log = log;
    }

    private string ConfigPath => Path.Combine(_appDirectoryProvider.GetAppDirectory(), "config.json");

    public DeEarthXConfig Get()
    {
        lock (_lock)
        {
            if (_cache is not null)
            {
                return _cache;
            }

            var path = ConfigPath;
            DeEarthXConfig config;
            if (!File.Exists(path))
            {
                config = DeEarthXConfig.CreateDefault();
                try
                {
                    WriteInternal(config);
                }
                catch (Exception ex)
                {
                    _log.Error("写入默认配置文件失败", ex);
                }
            }
            else
            {
                try
                {
                    var json = File.ReadAllText(path);
                    config = JsonSerializer.Deserialize<DeEarthXConfig>(json, DeEarthXJsonOptions.Default)
                             ?? DeEarthXConfig.CreateDefault();
                }
                catch (Exception ex)
                {
                    _log.Error("读取配置文件失败，使用默认配置", ex);
                    config = DeEarthXConfig.CreateDefault();
                }
            }

            config = ApplyEnvironmentOverrides(config);
            _cache = config;
            _log.Debug("Loaded config", config);
            return config;
        }
    }

    public void Write(DeEarthXConfig config)
    {
        lock (_lock)
        {
            try
            {
                PreserveEnvOverriddenFields(config);
                WriteInternal(config);
                _cache = config;
                _log.Info("Config file written successfully");
            }
            catch (Exception ex)
            {
                _log.Error("写入配置文件失败", ex);
            }
        }
    }

    /// <summary>
    /// 环境变量覆盖只影响运行时，不应被持久化。
    ///
    /// Get() 返回的是 ApplyEnvironmentOverrides 之后的生效值；前端「读取-修改-写回」时
    /// 会把临时覆盖值（如 DEEARTHX_PORT/DEEARTHX_HOST）固化进 config.json，导致下次
    /// 默认启动的端口/绑定地址被改变（P6）。这里在落盘前，把「存在对应环境变量」的
    /// 字段回填为原持久值。
    /// </summary>
    private void PreserveEnvOverriddenFields(DeEarthXConfig config)
    {
        DeEarthXConfig persisted;
        try
        {
            persisted = File.Exists(ConfigPath)
                ? JsonSerializer.Deserialize<DeEarthXConfig>(File.ReadAllText(ConfigPath), DeEarthXJsonOptions.Default)
                  ?? DeEarthXConfig.CreateDefault()
                : DeEarthXConfig.CreateDefault();
        }
        catch
        {
            // 原文件损坏时无法判断「原值」，保持传入值不动（本次写入会修复文件）。
            return;
        }

        var defaults = DeEarthXConfig.CreateDefault();
        if (!string.IsNullOrEmpty(GetRawEnv("DEEARTHX_PORT")))
            config.Port = persisted.Port ?? defaults.Port;
        if (!string.IsNullOrEmpty(GetRawEnv("DEEARTHX_HOST")))
            config.Host = persisted.Host ?? defaults.Host;
        if (!string.IsNullOrEmpty(GetRawEnv("DEEARTHX_JAVA_PATH")))
            config.JavaPath = persisted.JavaPath;
        if (!string.IsNullOrEmpty(GetRawEnv("DEEARTHX_OAF")))
            config.Oaf = persisted.Oaf;
        if (!string.IsNullOrEmpty(GetRawEnv("DEEARTHX_AUTO_ZIP")))
            config.AutoZip = persisted.AutoZip;

        if (config.Mirror is not null && persisted.Mirror is not null)
        {
            if (!string.IsNullOrEmpty(GetRawEnv("DEEARTHX_MIRROR_BMCLAPI")))
                config.Mirror.Bmclapi = persisted.Mirror.Bmclapi;
            if (!string.IsNullOrEmpty(GetRawEnv("DEEARTHX_MIRROR_MCIMIRROR")))
                config.Mirror.Mcimirror = persisted.Mirror.Mcimirror;
            if (!string.IsNullOrEmpty(GetRawEnv("DEEARTHX_MIRROR_MCIMIRROR_MODRINTH_ONLY")))
                config.Mirror.McimirrorModrinthOnly = persisted.Mirror.McimirrorModrinthOnly;
        }

        if (config.Filter is not null && persisted.Filter is not null)
        {
            if (!string.IsNullOrEmpty(GetRawEnv("DEEARTHX_FILTER_HASHES")))
                config.Filter.Hashes = persisted.Filter.Hashes;
            if (!string.IsNullOrEmpty(GetRawEnv("DEEARTHX_FILTER_DEXPUB")))
                config.Filter.Dexpub = persisted.Filter.Dexpub;
            if (!string.IsNullOrEmpty(GetRawEnv("DEEARTHX_FILTER_MIXINS")))
                config.Filter.Mixins = persisted.Filter.Mixins;
            if (!string.IsNullOrEmpty(GetRawEnv("DEEARTHX_FILTER_MODRINTH")))
                config.Filter.Modrinth = persisted.Filter.Modrinth;
            if (!string.IsNullOrEmpty(GetRawEnv("DEEARTHX_FILTER_MCMOD")))
                config.Filter.McmodFilter = persisted.Filter.McmodFilter;
        }
    }

    public void Reload()
    {
        lock (_lock)
        {
            _cache = null;
        }
    }

    private void WriteInternal(DeEarthXConfig config)
    {
        var path = ConfigPath;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(config, BuildWriteOptions());
        File.WriteAllText(path, json);
    }

    private static JsonSerializerOptions BuildWriteOptions()
    {
        var opts = new JsonSerializerOptions(DeEarthXJsonOptions.Default) { WriteIndented = true };
        return opts;
    }

    private static DeEarthXConfig ApplyEnvironmentOverrides(DeEarthXConfig c)
    {
        var mirror = c.Mirror;
        var filter = c.Filter;

        var result = new DeEarthXConfig
        {
            Mirror = new MirrorConfig
            {
                Bmclapi = GetEnvBool("DEEARTHX_MIRROR_BMCLAPI", mirror.Bmclapi),
                Mcimirror = GetEnvBool("DEEARTHX_MIRROR_MCIMIRROR", mirror.Mcimirror),
                McimirrorModrinthOnly = GetEnvBoolNullable("DEEARTHX_MIRROR_MCIMIRROR_MODRINTH_ONLY", mirror.McimirrorModrinthOnly)
            },
            Filter = new FilterConfig
            {
                Hashes = GetEnvBool("DEEARTHX_FILTER_HASHES", filter.Hashes),
                Dexpub = GetEnvBool("DEEARTHX_FILTER_DEXPUB", filter.Dexpub),
                Mixins = GetEnvBool("DEEARTHX_FILTER_MIXINS", filter.Mixins),
                Modrinth = GetEnvBool("DEEARTHX_FILTER_MODRINTH", filter.Modrinth),
                McmodFilter = GetEnvBoolNullable("DEEARTHX_FILTER_MCMOD", filter.McmodFilter ?? false)
            },
            Oaf = GetEnvBool("DEEARTHX_OAF", c.Oaf),
            AutoZip = GetEnvBool("DEEARTHX_AUTO_ZIP", c.AutoZip),
            Port = GetEnvInt("DEEARTHX_PORT", c.Port ?? DeEarthXConfig.CreateDefault().Port!.Value),
            Host = GetEnvString("DEEARTHX_HOST", c.Host ?? DeEarthXConfig.CreateDefault().Host!),
            JavaPath = GetEnvStringNullable("DEEARTHX_JAVA_PATH", c.JavaPath),
            // 优化与日志配置没有环境变量入口，原样保留，避免被默认值覆盖。
            Optimization = c.Optimization ?? OptimizationConfig.CreateDefault(),
            Log = c.Log ?? LogConfig.CreateDefault()
        };

        return result;
    }

    private static string? GetRawEnv(string key) => Environment.GetEnvironmentVariable(key);

    private static bool GetEnvBool(string key, bool defaultValue)
    {
        var raw = GetRawEnv(key);
        if (string.IsNullOrEmpty(raw))
        {
            return defaultValue;
        }
        return raw.Equals("true", StringComparison.OrdinalIgnoreCase)
               || raw == "1"
               || raw.Equals("yes", StringComparison.OrdinalIgnoreCase);
    }

    private static bool? GetEnvBoolNullable(string key, bool? defaultValue)
    {
        var raw = GetRawEnv(key);
        if (string.IsNullOrEmpty(raw))
        {
            return defaultValue;
        }
        return raw.Equals("true", StringComparison.OrdinalIgnoreCase)
               || raw == "1"
               || raw.Equals("yes", StringComparison.OrdinalIgnoreCase);
    }

    private static int GetEnvInt(string key, int defaultValue)
    {
        var raw = GetRawEnv(key);
        if (string.IsNullOrEmpty(raw))
        {
            return defaultValue;
        }
        return int.TryParse(raw, out var v) ? v : defaultValue;
    }

    private static int? GetEnvIntNullable(string key, int? defaultValue)
    {
        var raw = GetRawEnv(key);
        if (string.IsNullOrEmpty(raw))
        {
            return defaultValue;
        }
        return int.TryParse(raw, out var v) ? v : defaultValue;
    }

    private static string GetEnvString(string key, string defaultValue)
    {
        var raw = GetRawEnv(key);
        return string.IsNullOrEmpty(raw) ? defaultValue : raw;
    }

    private static string? GetEnvStringNullable(string key, string? defaultValue)
    {
        var raw = GetRawEnv(key);
        return string.IsNullOrEmpty(raw) ? defaultValue : raw;
    }
}
