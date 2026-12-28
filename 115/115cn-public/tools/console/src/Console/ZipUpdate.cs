using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Dnf115;

// Only the signed v2 channel can select these two complete, fixed layouts.
// No archive member is ever used to construct a path outside this list.
internal static class ZipUpdate
{
    internal static readonly string[] ServerFiles =
    [
        "Server/DNF115CN.Game.dll", "Server/DNF115CN.Persistence.dll",
        "Server/DNF115CN.Protocol.dll", "Server/DNF115CN.Pvf.dll", "Server/DNF115CN.Server.dll"
    ];
    internal static readonly string[] AllFiles = [.. ServerFiles, ConsoleUpdate.Files[1], ConsoleUpdate.Files[2]];
    const string Folder = "Console/updates-v2/";
    const string Current = Folder + "installed.json";
    const string Pending = Folder + "pending.json";
    internal static string CurrentText { get; private set; } = AppInfo.CurrentText;

    // ZIP 的签名、条目和暂存名不变；仅把固定的控制台条目映射到本次启动的文件。
    static string PathFor(AppPaths paths, string name) => ServerUpdate.Target(paths.Root, paths.InstalledName(name));
    static string Cache(AppPaths paths, UpdateRelease release) => PathFor(paths, Folder + release.Sha256 + ".zip");

    // Keep the signed ZIP for interrupted installs and repair. Even a valid
    // bridge .done must never roll back a newer server-only release on restart.
    internal static bool Resume(AppPaths paths)
    {
        if (!File.Exists(PathFor(paths, Pending)) && !File.Exists(PathFor(paths, Current))) return false;
        using var stream = typeof(ZipUpdate).Assembly.GetManifestResourceStream("update.verify")
            ?? throw new InvalidDataException();
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return Resume(paths, bytes.ToArray(), () =>
        {
            using var server = new Core(paths, new Settings()).ServerProcess();
            if (server != null) throw new Trouble("请先停服", "请先停止本目录服务，再打开控制台完成更新。");
        });
    }

    internal static bool Resume(AppPaths paths, byte[] key, Action ensureStopped)
    {
        UpdateRelease? Read(string name)
        {
            var file = new FileInfo(PathFor(paths, name));
            if (!file.Exists) return null;
            if (file.Length > 4096) throw new InvalidDataException();
            var r = JsonSerializer.Deserialize<UpdateRelease>(File.ReadAllBytes(file.FullName));
            if (r == null || r.Format is not (2 or 3)) throw new InvalidDataException();
            r.Verify(key);
            return r;
        }
        var pending = Read(Pending);
        var installed = Read(Current);
        var release = pending ?? installed;
        if (release == null) return false;
        if (new Version(release.Version) < new Version(AppInfo.CurrentText) ||
            pending != null && installed != null && new Version(pending.Version) <= new Version(installed.Version))
            throw new InvalidDataException();
        using var zip = File.OpenRead(Cache(paths, release));
        if (zip.Length != release.Size || Convert.ToHexString(SHA256.HashData(zip)) != release.Sha256)
            throw new Trouble("更新缓存损坏", "请恢复更新前的程序备份，暂不启动混合版本。");
        zip.Position = 0;
        string stage = Path.Combine(paths.Root, ".dnf115-repair-" + Guid.NewGuid().ToString("N"));
        try
        {
            Apply(paths, zip, release, stage, ensureStopped, CancellationToken.None, pending != null, true);
            CurrentText = release.Version;
            return true;
        }
        finally
        {
            try { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    // Caller verified the release signature, length and SHA256 on this same stream.
    internal static void Install(AppPaths paths, Stream zip, UpdateRelease release, string stage,
        Action ensureStopped, CancellationToken token) =>
        Apply(paths, zip, release, stage, ensureStopped, token, true, false);

    static void Apply(AppPaths paths, Stream stream, UpdateRelease release, string stage, Action ensureStopped,
        CancellationToken token, bool commit, bool resume)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, true, Encoding.UTF8);
        var layout = zip.Entries.Count == ServerFiles.Length ? ServerFiles : AllFiles;
#if UPDATE_BRIDGE
        // 跳板自身无法开服；第二轮必须包含真正的控制台，五 DLL 包不能提交回执。
        if (layout != AllFiles) throw new Trouble("服务端更新暂不可用", "更新源暂时缺少完整程序包，请稍后重试。");
#endif
        if (zip.Entries.Count != layout.Length || layout.Any(n => zip.GetEntry(n) == null))
            throw new InvalidDataException();
        var plan = new List<string>();
        long remaining = 192L << 20;
        Version? launcher = null;
        foreach (string name in layout)
        {
            token.ThrowIfCancellationRequested();
            string target = PathFor(paths, name);
            var entry = zip.GetEntry(name)!;
            if (entry.Length <= 0 || entry.Length > remaining) throw new InvalidDataException();
            remaining -= entry.Length;
            bool match = false;
            if (File.Exists(target) && new FileInfo(target).Length == entry.Length)
            {
                using var source = entry.Open();
                using var existing = File.OpenRead(target);
                match = SHA256.HashData(source).SequenceEqual(SHA256.HashData(existing));
            }
            string candidate = target;
            if (!match)
            {
                candidate = Path.Combine(stage, name);
                Directory.CreateDirectory(Path.GetDirectoryName(candidate)!);
                entry.ExtractToFile(candidate);
                if (new FileInfo(candidate).Length != entry.Length) throw new InvalidDataException();
                plan.Add(name);
            }
            if (name.EndsWith(".exe", StringComparison.Ordinal))
            {
                if (!Version.TryParse(FileVersionInfo.GetVersionInfo(candidate).FileVersion, out var v) ||
                    v.Build < 0 || v.Revision > 0) throw new InvalidDataException();
                v = new Version(v.ToString(3));
#if UPDATE_BRIDGE
                if (v <= new Version(AppInfo.CurrentText)) throw new InvalidDataException();
#endif
                if (v < new Version(AppInfo.CurrentText) || v > new Version(release.Version) ||
                    launcher != null && v != launcher) throw new InvalidDataException();
                launcher = v;
            }
        }
        if (!commit && plan.Count == 0) return;
        ensureStopped();
        token.ThrowIfCancellationRequested();
        string active = PathFor(paths, Current), pending = PathFor(paths, Pending);
        if (!resume)
        {
            if (File.Exists(pending)) throw new Trouble("上次更新未完成", "请重新启动控制台完成更新。");
            Directory.CreateDirectory(Path.GetDirectoryName(active)!);
            stream.Position = 0;
            string cached = Path.Combine(stage, "verified.zip");
            using (var copy = new FileStream(cached, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.CopyTo(copy);
                copy.Flush(true);
            }
            File.Move(cached, Cache(paths, release), true);
            string receipt = Path.Combine(stage, "release.json");
            File.WriteAllBytes(receipt, JsonSerializer.SerializeToUtf8Bytes(release));
            token.ThrowIfCancellationRequested();
            File.Move(receipt, pending);
        }

        var backup = Path.Combine(paths.Root, "更新备份-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6]);
        var moved = new Stack<(string Target, string? Old)>();
        try
        {
            ensureStopped();
            if (commit && File.Exists(active))
            {
                string previous = Path.Combine(backup, Current);
                Directory.CreateDirectory(Path.GetDirectoryName(previous)!);
                File.Copy(active, previous);
            }
            foreach (string name in plan)
            {
                string target = PathFor(paths, name);
                string? old = null;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (File.Exists(target))
                {
                    old = Path.Combine(backup, paths.InstalledName(name));
                    Directory.CreateDirectory(Path.GetDirectoryName(old)!);
                    File.Move(target, old);
                }
                moved.Push((target, old));
                File.Move(Path.Combine(stage, name), target);
            }
            if (commit) File.Move(pending, active, true);
        }
        catch
        {
            bool restored = true;
            foreach (var (target, old) in moved)
                try
                {
                    if (old == null) File.Delete(target);
                    else File.Move(old, target, true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { restored = false; }
            if (!restored) throw new Trouble("更新未完成", $"请停止服务并重启控制台重试。原程序保存在「{Path.GetFileName(backup)}」。");
            if (!resume) File.Delete(pending);
            throw;
        }
    }
}
