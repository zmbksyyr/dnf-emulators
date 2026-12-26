using System.IO.Compression;
using System.Security.Cryptography;

namespace Dnf115;

// The 1.0.3–5 installer accepts exactly three files. Its signed console contains
// the matching server release. Never read a payload from the installation folder.
internal static class ServerUpdate
{
    static readonly string[] Required =
    [
        "Server/DNF115CN.Server.exe", "Server/DNF115CN.Game.dll",
        "Server/DNF115CN.Protocol.dll", "Server/DNF115CN.Persistence.dll",
        "Server/DNF115CN.Server.dll", "Server/DNF115CN.Pvf.dll",
        "Server/config/mist-dungeon-kinds.json", "Server/config/shop-extra.json",
        "Server/wwwroot/gm-v18/index.html"
    ];

    static string Target(string root, string name)
    {
        if (name.Split('/').Any(part => part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidDataException();
        var file = new FileInfo(Path.Combine(root, name));
        if (!file.FullName.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || Directory.Exists(file.FullName) || file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException();
        for (var d = file.Directory; d != null; d = d.Parent)
        {
            if (d.Exists && d.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
            if (string.Equals(d.FullName, root, StringComparison.OrdinalIgnoreCase)) break;
        }
        return file.FullName;
    }

    static byte[] Digest(string path)
    {
        using var stream = File.OpenRead(path);
        return SHA256.HashData(stream);
    }

    internal static bool Apply(AppPaths paths)
    {
        using var payload = typeof(ServerUpdate).Assembly.GetManifestResourceStream("expanded.server.zip");
        if (payload == null) return false;
        var stamp = Target(paths.Root, "Console/server-update-" + AppInfo.CurrentText + ".done");
        var id = Convert.ToHexString(SHA256.HashData(payload));
        if (File.Exists(stamp) && File.ReadAllText(stamp) == id && Required.All(n => File.Exists(Target(paths.Root, n))))
            return true;
        if (!File.Exists(paths.ServerConfig) || !File.Exists(paths.HostExe) || !File.Exists(paths.LoginTemplate))
            throw new Trouble("安装不完整", "请在原三合一目录内更新，保留 Server 和 Console 目录后重新打开控制台。");
        void Stopped()
        {
            using var process = new Core(paths, new Settings()).ServerProcess();
            if (process != null)
                throw new Trouble("请先停服", "本目录的服务端还在运行。请正常停服，再打开控制台完成更新。");
        }
        Stopped();
        payload.Position = 0;
        using var zip = new ZipArchive(payload, ZipArchiveMode.Read);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stage = Directory.CreateDirectory(Path.Combine(paths.Root, ".dnf115-server-" + Guid.NewGuid().ToString("N"))).FullName;
        var backup = Path.Combine(paths.Root, "服务端更新备份-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6]);
        var plan = new List<(string Source, string Destination, string Old)>();
        var done = new Stack<(string Destination, string? Old)>();
        try
        {
            long remaining = 96L * 1024 * 1024;
            foreach (var entry in zip.Entries)
            {
                string name = entry.FullName;
                if (!names.Add(name) || entry.Length > remaining ||
                    !Required.Contains(name) && !name.StartsWith("Server/wwwroot/gm-v18/", StringComparison.Ordinal))
                    throw new InvalidDataException();
                remaining -= entry.Length;
                string target = Target(paths.Root, name);
                // Configuration is seeded only once. Never replace local operator edits.
                if (name.StartsWith("Server/config/", StringComparison.Ordinal) && File.Exists(target)) continue;
                string source = Path.Combine(stage, name);
                Directory.CreateDirectory(Path.GetDirectoryName(source)!);
                entry.ExtractToFile(source);
                if (new FileInfo(source).Length != entry.Length) throw new InvalidDataException();
                if (File.Exists(target) && Digest(source).SequenceEqual(Digest(target))) continue;
                plan.Add((source, target, Path.Combine(backup, name)));
            }
            if (!Required.All(names.Contains)) throw new InvalidDataException();
            Stopped();
            foreach (var (source, target, old) in plan)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (File.Exists(target))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(old)!);
                    File.Replace(source, target, old);
                    done.Push((target, old));
                }
                else
                {
                    File.Move(source, target);
                    done.Push((target, null));
                }
            }
            string pending = Path.Combine(stage, "complete");
            File.WriteAllText(pending, id);
            File.Move(pending, stamp, overwrite: true);
            return true;
        }
        catch
        {
            bool restored = true;
            foreach (var (target, old) in done)
                try
                {
                    if (old == null) File.Delete(target);
                    else File.Move(old, target, overwrite: true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { restored = false; }
            if (!restored) throw new Trouble("未完成更新", $"请停止本目录的服务并重新打开控制台。原文件保存在「{Path.GetFileName(backup)}」。");
            throw;
        }
        finally
        {
            try { Directory.Delete(stage, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
