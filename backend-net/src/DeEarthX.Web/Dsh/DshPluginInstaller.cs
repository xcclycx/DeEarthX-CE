using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeEarthX.Web.Dsh;

/// <summary>
/// 识别并安装「DSH 插件」。
///
/// DSH 插件（cordis 插件）没有 DeEarthX 的 manifest.json，标志是
/// <c>package.json</c> + <c>cordis.patch.yml</c> / 包名含 dsh。
/// 这类插件属于 AI 模式的内嵌 DSH，必须装进 DSH 的 profile（node_modules），
/// 而不是普通插件目录——否则会报“插件包中未找到 manifest.json”。
/// </summary>
public static class DshPluginInstaller
{
    private static readonly string[] DshMarkers = { "cordis.patch.yml", "cordis.yml", "dsh-plugin.json" };

    /// <summary>尝试按 DSH 插件安装；返回 false 表示这不是 DSH 插件（交给普通插件流程）。</summary>
    public static bool TryInstall(byte[] zipBytes, string appDir, out string message)
    {
        message = string.Empty;
        try
        {
            using var archive = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);

            // 找根目录或一层子目录下的 package.json
            var candidates = archive.Entries
                .Where(e => e.FullName.EndsWith("package.json", StringComparison.OrdinalIgnoreCase))
                .Where(e => e.FullName.Count(c => c == '/') <= 1)
                .OrderBy(e => e.FullName.Count(c => c == '/'))
                .ToList();
            if (candidates.Count == 0) return false;

            var packageEntry = candidates[0];
            var prefix = packageEntry.FullName[..^"package.json".Length]; // "" 或 "dir/"

            JsonNode? packageJson;
            using (var reader = new StreamReader(packageEntry.Open()))
            {
                packageJson = JsonNode.Parse(reader.ReadToEnd());
            }
            if (packageJson is not JsonObject package) return false;

            var name = package["name"]?.GetValue<string>()?.Trim();
            if (string.IsNullOrWhiteSpace(name)) return false;

            var hasCordis = archive.Entries.Any(e =>
                e.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                DshMarkers.Any(m => e.FullName.EndsWith(m, StringComparison.OrdinalIgnoreCase)));
            var looksDsh = hasCordis
                || package["dsh"] is not null
                || package["cordis"] is not null
                || name.Contains("dsh", StringComparison.OrdinalIgnoreCase);

            if (!looksDsh) return false;

            var dshHome = ResolveDshHome(appDir);
            var safeName = name.Replace('/', '-').Replace('\\', '-').Replace("@", string.Empty);
            var target = Path.Combine(dshHome, "profiles", "web", "node_modules", name.Replace('/', Path.DirectorySeparatorChar));
            if (Directory.Exists(target)) Directory.Delete(target, true);
            Directory.CreateDirectory(target);

            // 解出包内容（去掉顶层目录前缀）
            foreach (var entry in archive.Entries)
            {
                if (!entry.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                var relative = entry.FullName[prefix.Length..];
                if (string.IsNullOrEmpty(relative)) continue;
                var dest = Path.GetFullPath(Path.Combine(target, relative));
                if (!dest.StartsWith(target, StringComparison.Ordinal)) continue; // 防目录穿越

                if (relative.EndsWith('/'))
                {
                    Directory.CreateDirectory(dest);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    using var input = entry.Open();
                    using var output = File.Create(dest);
                    input.CopyTo(output);
                }
            }

            // profile/package.json 存在时登记依赖，保证 DSH 重新安装依赖后仍能加载
            TryRegisterDependency(dshHome, name!, target);

            message = $"已识别为 DSH 插件「{name}」，已安装到 AI 模式的内嵌 DSH（重启 AI 模式后生效）";
            return true;
        }
        catch
        {
            // 任何解析失败都退回普通插件流程，由它给出具体错误
            return false;
        }
    }

    private static string ResolveDshHome(string appDir)
    {
        try
        {
            var settingsPath = Path.Combine(appDir, "dsh-settings.json");
            if (File.Exists(settingsPath))
            {
                var settings = JsonNode.Parse(File.ReadAllText(settingsPath));
                var home = settings?["home"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(home) && Directory.Exists(home)) return home!;
            }
        }
        catch { /* 忽略，回退默认目录 */ }

        return Path.Combine(appDir, "dsh-home");
    }

    private static void TryRegisterDependency(string dshHome, string name, string target)
    {
        try
        {
            var profileDir = Path.Combine(dshHome, "profiles", "web");
            var packagePath = Path.Combine(profileDir, "package.json");
            if (!File.Exists(packagePath)) return;

            var root = JsonNode.Parse(File.ReadAllText(packagePath)) as JsonObject ?? new JsonObject();
            var deps = root["dependencies"] as JsonObject ?? new JsonObject();
            deps[name] = "file:" + target.Replace('\\', '/');
            root["dependencies"] = deps;

            File.WriteAllText(packagePath, root.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }));
        }
        catch { /* 登记失败不影响已解出的插件文件 */ }
    }
}
