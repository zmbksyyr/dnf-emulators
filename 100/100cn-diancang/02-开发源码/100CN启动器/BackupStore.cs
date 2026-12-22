using System.Globalization;
using System.IO.Compression;

internal sealed class BackupStore(string workspace, string serverDir)
{
    private const string AutomaticPrefix = "单机存档-";
    private const string ManualPrefix = "手动存档-";
    private static readonly string[] StateFiles =
        ["store.json", "auction.json", "activities.json", "convenience.json","shortcut-sale.json","shortcut-disjoint.json",SoloProfile.FileName];

    private readonly string stateDir = Path.Combine(serverDir, "state");
    public string Folder { get; } = Path.Combine(new LocalPaths(workspace).Backup, "独立单机存档备份");

    public string? CreateManual()
    {
        if (!Directory.Exists(stateDir)) return null;

        // 与 FreshRoot 使用同一把锁，直至完整的 ZIP 已发布才允许重新开服。
        using var guard = File.Open(Path.Combine(stateDir, "server.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (!File.Exists(Path.Combine(stateDir, "store.json"))) return null;

        Directory.CreateDirectory(Folder);
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        string stem = ManualPrefix + stamp;
        string temp = Path.Combine(Folder, $".{stem}-{Guid.NewGuid():N}.tmp");
        bool pending = false;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                pending = true;
                using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                {
                    foreach (string name in StateFiles)
                    {
                        string path = Path.Combine(stateDir, name);
                        if (name != "store.json" && !File.Exists(path)) continue;
                        archive.CreateEntryFromFile(path, "state/" + name, CompressionLevel.Fastest);
                    }
                }
                output.Flush(flushToDisk: true);
            }

            // 同目录改名使列表只见到完整的备份。同毫秒重名也不覆盖旧档。
            string file = stem + ".zip";
            if (File.Exists(Path.Combine(Folder, file))) file = $"{stem}-{Guid.NewGuid():N}.zip";
            File.Move(temp, Path.Combine(Folder, file), overwrite: false);
            pending = false;
            return file;
        }
        finally
        {
            if (pending)
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    public object[] List()
    {
        var folder = new DirectoryInfo(Folder);
        if (!folder.Exists) return [];

        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true,
            RecurseSubdirectories = false
        };
        var candidates = folder.EnumerateFiles("*.zip", options)
            .Where(file => file.Name.StartsWith(AutomaticPrefix, StringComparison.Ordinal) ||
                           file.Name.StartsWith(ManualPrefix, StringComparison.Ordinal))
            .OrderByDescending(file => file.LastWriteTimeUtc);

        var result = new List<object>(100);
        foreach (var file in candidates)
        {
            try
            {
                // 仅查 ZIP 目录，不解压、不解析任何角色数据。
                using var archive = ZipFile.OpenRead(file.FullName);
                string[] files = StateFiles.Where(name => archive.GetEntry("state/" + name) != null).ToArray();
                if (!files.Contains("store.json")) continue;
                result.Add(new
                {
                    name = file.Name,
                    time = file.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    size = FormatSize(file.Length),
                    kind = file.Name.StartsWith(ManualPrefix, StringComparison.Ordinal) ? "手动" : "自动",
                    files
                });
                if (result.Count == 100) break;
            }
            catch (InvalidDataException) { } // 损坏、占用或刚刚被移动的单份备份不影响其他条目。
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return result.ToArray();
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1_073_741_824 => $"{bytes / 1073741824d:0.##} GB",
        >= 1_048_576 => $"{bytes / 1048576d:0.##} MB",
        >= 1_024 => $"{bytes / 1024d:0.##} KB",
        _ => $"{bytes} B"
    };
}
