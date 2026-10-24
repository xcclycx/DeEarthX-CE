using DeEarthX.Core.Abstractions;

namespace DeEarthX.Infrastructure;

public sealed class AppDirectoryProvider : IAppDirectoryProvider
{
    public const string DevEnvironmentFlag = "DEEARTHX_DEV";

    /// <summary>系统级安装目录前缀（这些位置普通用户不可写，数据必须落到用户配置目录）。</summary>
    private static readonly string[] SystemInstallPrefixes =
    {
        "/usr/", "/opt/", "/snap/", "/lib/", "/var/lib/", "/bin/", "/sbin/"
    };

    public string GetAppDirectory()
    {
        if (IsDevelopment())
        {
            return Directory.GetCurrentDirectory();
        }

        var appDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DeEarthX");

        try
        {
            Directory.CreateDirectory(appDataDir);
        }
        catch
        {
            return Directory.GetCurrentDirectory();
        }

        return appDataDir;
    }

    /// <summary>
    /// 判断是否运行在「开发 / 便携」目录（此时数据就近存放于程序目录）。
    ///
    /// 安装版（Windows 的 Program Files、Linux 的 /usr/lib 等只读位置）必须返回 false，
    /// 否则 config.json / plugins / logs 会尝试写入只读目录导致启动失败。
    /// </summary>
    private static bool IsDevelopment()
    {
        if (Environment.GetEnvironmentVariable(DevEnvironmentFlag) == "1")
        {
            return true;
        }

        var cwd = Directory.GetCurrentDirectory();

        // Windows 安装目录
        if (cwd.Contains("program files", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Linux / macOS 系统安装目录（deb、rpm、AppImage 解包到 /opt 等）
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            foreach (var prefix in SystemInstallPrefixes)
            {
                if (cwd.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return false;
                }
            }
        }

        // 目录本身不可写 → 一定是安装版，数据应落到用户配置目录
        if (!IsDirectoryWritable(cwd))
        {
            return false;
        }

        return true;
    }

    /// <summary>探测目录是否可写（不产生残留文件）。</summary>
    private static bool IsDirectoryWritable(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, $".dex-write-probe-{Guid.NewGuid():N}");
            using (File.Create(probe, 1, FileOptions.DeleteOnClose))
            {
                // 打开即验证；DeleteOnClose 保证句柄释放后自动删除。
            }
            return true;
        }
        catch
        {
            return false;
        }
    }
}
