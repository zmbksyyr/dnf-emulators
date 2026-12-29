using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Dnf115;

internal static class ServerUpdate
{
    internal static string Target(string root, string name)
    {
        if (name.Split('/').Any(part => part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidDataException();
        var file = new FileInfo(Path.Combine(root, name));
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (!file.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || Directory.Exists(file.FullName) || file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException();
        for (var d = file.Directory; d != null; d = d.Parent)
        {
            if (d.Exists && d.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
            if (string.Equals(d.FullName, root, StringComparison.OrdinalIgnoreCase)) break;
        }
        return file.FullName;
    }

    static string Digest(string file)
    {
        using var input = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(input));
    }
    static Stream? Resource(string name) => typeof(ServerUpdate).Assembly.GetManifestResourceStream(name);

    // v2 的五个 DLL 始终由签名回执管理；内嵌包只负责其余运行库、工具、网页与缺少的配置。
    public static bool Apply(AppPaths p)
    {
        bool updated = ZipUpdate.Resume(p);
        using var payload = Resource("selfrepair.runtime");
        // 普通源码构建不携带运行包，不依赖发行目录也可以打开设置。
        if (payload == null && !updated && !File.Exists(p.HostExe) && !File.Exists(p.ServerConfig)) return false;
        var current = AppInfo.DisplayVersion(ZipUpdate.CurrentText);
        string stamp = Target(p.Root, $"Console/updates-v2/selfrepair-{current}.done");
        if (payload == null) stamp += ".standalone";
        bool applied = File.Exists(stamp);
        bool bundled = payload != null || updated;
        using var running = new Core(p, new Settings()).ServerProcess();
        if (running != null)
        {
            if (!applied) throw new IOException("请先停服，再打开控制台。");
            return bundled;
        }
        if (applied && !SelfRepairSave.NeedUpgrade(p)) return bundled;
        string id = current + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8];
        string backup = Path.GetDirectoryName(Target(p.Root, $"自修升级备份/{id}/files.json"))!;
        string stage = Path.Combine(p.Root, ".selfrepair-" + Guid.NewGuid().ToString("N"));
        var changed = new Stack<(string Name, string? Original)>();
        try
        {
            if (!File.Exists(p.ServerConfig) || !File.Exists(p.HostExe) || (bundled && !File.Exists(p.LoginTemplate)))
                throw new InvalidDataException("请从完整安装目录运行。");
            // Before moving any additional files, reject ambiguous or damaged saves.
            bool migrate = SelfRepairSave.NeedUpgrade(p);
            Directory.CreateDirectory(stage);
            using var zip = payload == null ? null : new ZipArchive(payload, ZipArchiveMode.Read);
            var plan = new List<string>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long budget = 256L << 20;
            foreach (var entry in zip?.Entries.AsEnumerable() ?? [])
            {
                string name = entry.FullName;
                if (!names.Add(name) || !name.StartsWith("Server/", StringComparison.Ordinal) ||
                    name.Equals("Server/config/server.json", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("Server/data/", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("Server/ClientData/", StringComparison.OrdinalIgnoreCase) ||
                    ZipUpdate.ServerFiles.Contains(name, StringComparer.OrdinalIgnoreCase) ||
                    name.EndsWith(".db", StringComparison.OrdinalIgnoreCase) || (budget -= entry.Length) < 0)
                    throw new InvalidDataException();
                string dest = Target(p.Root, name);
                if (File.Exists(dest))
                {
                    if (name.StartsWith("Server/config/", StringComparison.Ordinal)) continue;
                    using var input = entry.Open();
                    if (new FileInfo(dest).Length == entry.Length &&
                        Convert.ToHexString(SHA256.HashData(input)) == Digest(dest)) continue;
                }
                string temp = Path.Combine(stage, name);
                Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
                entry.ExtractToFile(temp);
                if (new FileInfo(temp).Length != entry.Length) throw new InvalidDataException();
                plan.Add(name);
            }
            if (zip != null && (!names.Contains("Server/DnfSaveUpgrade.exe") || !names.Contains("Server/Schema/BootstrapSchema.sql") ||
                !names.Contains("Server/DNF115CN.Server.exe"))) throw new InvalidDataException();
            if (migrate && zip == null && !File.Exists(Path.Combine(p.ServerRoot, "DnfSaveUpgrade.exe")))
                throw new InvalidDataException("旧档升级需要配套 DnfSaveUpgrade 工具，请先部署完整服务端。");
            using var server = new Core(p, new Settings()).ServerProcess();
            if (server != null) throw new IOException("请先停服。");
            if (plan.Count > 0 || migrate || updated)
            {
                Directory.CreateDirectory(backup);
                File.WriteAllBytes(Path.Combine(backup, "files.json"), JsonSerializer.SerializeToUtf8Bytes(plan));
                if (File.Exists(p.SettingsPath)) File.Copy(p.SettingsPath, Path.Combine(backup, "console.json"));
                File.Copy(p.ServerConfig, Path.Combine(backup, "server.json"));
                foreach (var name in plan)
                {
                    string dest = Target(p.Root, name), temp = Path.Combine(stage, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    string? old = null;
                    if (File.Exists(dest))
                    {
                        old = Path.Combine(backup, name);
                        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
                        File.Replace(temp, dest, old);
                    }
                    else File.Move(temp, dest);
                    changed.Push((name, old));
                }
                SelfRepairSave.Prepare(p, backup);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(stamp)!);
            File.WriteAllText(Path.Combine(stage, "complete"), current);
            File.Move(Path.Combine(stage, "complete"), stamp, true);
            return bundled || migrate;
        }
        catch
        {
            SelfRepairSave.Restore(p, backup);
            foreach (var change in changed)
            {
                string dest = Target(p.Root, change.Name);
                if (change.Original == null) File.Delete(dest);
                else File.Move(change.Original, dest, true);
            }
            if (updated && !applied && ZipUpdate.CurrentText == AppInfo.CurrentText)
                RestorePrevious(p, stage);
            throw;
        }
        finally
        {
            try { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    // 只恢复与发布者指定的上一版文件摘要完全匹配的备份。
    static void RestorePrevious(AppPaths p, string stage)
    {
        using var stream = Resource("selfrepair.previous");
        if (stream == null) return; // 不根据目录名猜测回退版本。
        var expected = JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
        var files = ZipUpdate.AllFiles;
        string receipt = Target(p.Root, "Console/updates-v2/installed.json");
        foreach (var dir in Directory.EnumerateDirectories(p.Root, "更新备份-*").OrderDescending())
        {
            if (File.Exists(Path.Combine(dir, "Console/updates-v2/installed.json"))) continue;
            if (!files.All(n => expected.TryGetValue(n, out var hash) && File.Exists(Target(dir, p.InstalledName(n))) &&
                Digest(Target(dir, p.InstalledName(n))) == hash)) continue;
            var moved = new Stack<(string Target, string Old)>();
            Directory.CreateDirectory(stage);
            try
            {
                foreach (string n in files)
                {
                    var src = Target(dir, p.InstalledName(n));
                    string candidate = Path.Combine(stage, Guid.NewGuid().ToString("N"));
                    File.Copy(src, candidate);
                    if (Digest(candidate) != expected[n]) throw new InvalidDataException();
                    string live = Target(p.Root, p.InstalledName(n)), old = candidate + ".prev";
                    File.Move(live, old);
                    moved.Push((live, old));
                    File.Move(candidate, live);
                }
                File.Move(receipt, Path.Combine(stage, "rejected.json"));
                return;
            }
            catch
            {
                foreach (var pair in moved) File.Move(pair.Old, pair.Target, true);
                throw;
            }
        }
    }
}
