using System.Diagnostics;
using System.IO.Compression;

namespace Dnf100;

/// <summary>
/// 控制台整包更新：下载 zip（和成品目录一样的结构）→ 停服 → 备份存档 → 换文件 → 重新打开。
/// 旧文件先搬进 .update\old，控制台自己的 exe 最后换；中途出错或断电，都从 old 原样搬回来。
/// 存档（Server\runtime）、config\local.json、Script.pvf 和控制台设置永远不碰。
/// </summary>
internal sealed class ConsoleUpdate(string root)
{
    const string Exe = "DNF控制台.exe";
    /// <summary>整个目录跟着新版走：新包里没有的旧文件也撤掉，免得新旧程序混在一起。</summary>
    static readonly string[] Whole = [@"Server\bin\", @"Server\GmWeb\"];
    string Work => Path.Combine(root, ".update");
    string Old => Path.Combine(Work, "old");
    string Fresh => Path.Combine(Work, "new");
    string Done => Path.Combine(Work, "done");

    public static bool Kept(string relative)
    {
        string r = relative.Replace('/', '\\');
        bool Under(string dir) => r.StartsWith(dir, StringComparison.OrdinalIgnoreCase);
        bool Is(string file) => r.Equals(file, StringComparison.OrdinalIgnoreCase);
        return Under(@"Server\runtime\") || Is(@"Server\config\local.json") || Is(@"Server\Data\Pvf\Script.pvf") ||
            Under(@"Console\") && !Under(@"Console\登录器模板\") || Under(@"登录器\") || Under(@"存档备份\") || Under(@".update\");
    }

    public async Task Download(UpdateInfo info, Action<long, long> progress, CancellationToken cancel)
    {
        Clear();
        Directory.CreateDirectory(Work);
        string zip = Path.Combine(Work, "package.zip");
        await UpdateFeed.Download(info, zip, progress, cancel);
        await Task.Run(() => ZipFile.ExtractToDirectory(zip, Fresh), cancel);
        File.Delete(zip);
        foreach (string need in new[] { Exe, @"Server\bin\Serve100.Host.exe" })
            if (!File.Exists(Path.Combine(Fresh, need))) throw new InvalidDataException("更新包不完整，少了 " + need);
    }

    /// <summary>换文件。抛异常时已经退回原来的版本。</summary>
    public void Apply()
    {
        var files = Files(Fresh).Where(f => !Kept(f)).OrderBy(f => f.Equals(Exe, StringComparison.OrdinalIgnoreCase)).ToList();
        var incoming = files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string dir in Whole)
                if (Directory.Exists(Path.Combine(root, dir)) && files.Any(f => f.StartsWith(dir, StringComparison.OrdinalIgnoreCase)))
                    foreach (string stale in Files(Path.Combine(root, dir)).Select(f => dir + f).Where(f => !incoming.Contains(f)).ToList()) Move(root, Old, stale);
            foreach (string file in files)
            {
                if (File.Exists(Path.Combine(root, file))) Move(root, Old, file);
                Move(Fresh, root, file);
            }
            File.WriteAllText(Done, "");
        }
        catch { RollBack(); throw; }
    }

    /// <summary>打开控制台时调用：上次换到一半就退回去，换完了就清掉旧文件。</summary>
    public void Settle()
    {
        if (!Directory.Exists(Work)) return;
        if (Directory.Exists(Old) && !File.Exists(Done)) RollBack();
        for (int i = 0; i < 20; i++) { try { Clear(); return; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(500); } }
    }

    public void RollBack()
    {
        if (Directory.Exists(Old)) foreach (string file in Files(Old).ToList()) Move(Old, root, file);
        UpdateFeed.TryDelete(Done);
    }

    void Clear() { if (Directory.Exists(Work)) Directory.Delete(Work, true); }
    static IEnumerable<string> Files(string dir) => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dir, f));
    static void Move(string from, string to, string file)
    {
        string target = Path.Combine(to, file);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        for (int i = 0; ; i++)
            try { File.Move(Path.Combine(from, file), target, true); return; }
            catch (Exception e) when (i < 10 && e is (IOException or UnauthorizedAccessException)) { Thread.Sleep(300); } // 杀毒软件可能正在扫描
    }

    public void Restart() => Process.Start(new ProcessStartInfo(Path.Combine(root, Exe), "--updated") { UseShellExecute = false, WorkingDirectory = root });
}
