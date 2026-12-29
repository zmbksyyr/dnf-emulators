using Microsoft.Data.Sqlite;

namespace Dnf115;

/// <summary>Only installs an old, consistent database. The server owns schema upgrades and rollback.</summary>
internal static class LegacyImport
{
    internal static bool ExpandedRoot(string root) =>
        File.Exists(Path.Combine(root, "Server", "config", "mist-dungeon-kinds.json")) ||
        File.Exists(Path.Combine(root, "Server", "wwwroot", "gm-v18", "index.html"));

    static bool Plain(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
    static string Save(string root) => Path.Combine(root, "Server", "data", "dnf115cn.db");

    static bool OldInstall(string root) =>
        File.Exists(Path.Combine(root, "DNF115控制台.exe")) &&
        File.Exists(Path.Combine(root, "Server", "DNF115CN.Server.exe")) &&
        File.Exists(Path.Combine(root, "Server", "config", "server.json")) &&
        File.Exists(Save(root));

    static void CheckVacant(string db)
    {
        if (File.Exists(db) || Directory.Exists(db) ||
            new[] { "-wal", "-shm", "-journal" }.Any(s => File.Exists(db + s)))
            throw new Trouble("已有存档或日志", "未覆盖任何文件。请先确认当前目录的存档和数据库日志。");
    }

    internal static bool TryAuto(AppPaths target)
    {
        // In-place upgrades always use the installation's own database, never a neighbour.
        if (target.TestData != null || File.Exists(target.Database)) return false;
        CheckVacant(target.Database);
        var parent = Directory.GetParent(target.Root);
        if (parent == null) return false;
        try
        {
            // Limit discovery to named siblings. No recursion, no arbitrary databases
            // from a shared drive, backups, development directories or other games.
            var candidates = parent.EnumerateDirectories("DNF115*", new EnumerationOptions
            {
                RecurseSubdirectories = false,
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false
            }).Where(d => !string.Equals(d.FullName, target.Root, StringComparison.OrdinalIgnoreCase)
                && OldInstall(d.FullName)).Take(2).ToArray();
            if (candidates.Length == 0) return false;
            if (candidates.Length > 1)
                throw new Trouble("找到多份旧存档", "没有自动选择或覆盖。请在「设置 → 迁移旧存档」选择要沿用的旧版三合一目录。");
            Copy(target, candidates[0].FullName);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new Trouble("无法检查旧存档", "请在「设置 → 迁移旧存档」选择原来的三合一目录，并检查目录权限。");
        }
    }

    internal static void Copy(AppPaths target, string oldRoot)
    {
        var db = target.Database;
        CheckVacant(db);
        string stage = Path.Combine(target.DataDir, ".import-" + Guid.NewGuid().ToString("N"));
        string snapshot = Path.Combine(stage, "snapshot.db"), ready = Path.Combine(stage, "ready.db");
        try
        {
            oldRoot = Path.GetFullPath(oldRoot);
            if (!OldInstall(oldRoot))
                throw new Trouble("没有找到旧版存档", "请选择包含 DNF115控制台.exe 和 Server 文件夹的旧版三合一根目录。");
            // A previous gameplay release may already have upgraded its database.
            // Do not mistake a newer, unrelated standard edition for this schema.
            int maxVersion = ExpandedRoot(oldRoot) ? 83 : 72;
            Directory.CreateDirectory(target.DataDir);
            foreach (string root in new[] { oldRoot, target.Root })
                if (!Plain(root) || !Plain(Path.Combine(root, "Server")) || !Plain(Path.Combine(root, "Server", "data")))
                    throw new Trouble("存档目录是链接", "请选择真实安装目录，不会写入链接指向的存档。");

            string source = Save(oldRoot);
            if (!Plain(source) || File.Exists(source + "-journal"))
                throw new Trouble("旧存档尚未就绪", "请先用旧版正常开服再停服，确认旧存档可用。");
            // Deny writers while copying the old main file and committed WAL together.
            // Open only the private snapshot with SQLite: no checkpoint or SHM on the old install.
            using var main = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var wal = File.Exists(source + "-wal") && Plain(source + "-wal")
                ? File.Open(source + "-wal", FileMode.Open, FileAccess.Read, FileShare.Read) : null;
            if (main.Length < 100 || (wal == null && File.Exists(source + "-wal")))
                throw new Trouble("旧存档不完整", "未创建新存档，请检查原安装目录。");
            Directory.CreateDirectory(stage);
            using (var dest = File.Create(snapshot)) main.CopyTo(dest);
            if (wal is { Length: > 0 })
                using (var dest = File.Create(snapshot + "-wal")) wal.CopyTo(dest);
            using (var from = Open(snapshot, SqliteOpenMode.ReadWrite))
            using (var to = Open(ready, SqliteOpenMode.ReadWriteCreate))
            {
                Validate(from, maxVersion);
                from.BackupDatabase(to);
                using var cmd = to.CreateCommand();
                cmd.CommandText = "PRAGMA journal_mode=DELETE";
                if (!string.Equals(cmd.ExecuteScalar()?.ToString(), "delete", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
                Validate(to, maxVersion);
            }
            CheckVacant(db);
            File.Move(ready, db, overwrite: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException)
        {
            throw new Trouble("旧存档没有迁移", "请先正常关停旧服，确认存档完整且磁盘空间足够。原存档未改动，不会自动开空服。");
        }
        finally
        {
            // Only clean the unique files created by this attempt. Never touch the source.
            foreach (string path in new[] { snapshot, ready })
                foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" })
                    try { File.Delete(path + suffix); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            try { Directory.Delete(stage); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    static SqliteConnection Open(string file, SqliteOpenMode mode)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false, Mode = mode }.ToString());
        try { db.Open(); return db; }
        catch { db.Dispose(); throw; }
    }

    static void Validate(SqliteConnection db, int maxVersion)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT max(version) FROM schema_version";
        if (cmd.ExecuteScalar() is not long version || version < 1 || version > maxVersion) throw new InvalidDataException();
        cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name IN ('account','character','character_item')";
        if (cmd.ExecuteScalar() is not 3L) throw new InvalidDataException();
        cmd.CommandText = "PRAGMA integrity_check";
        if (cmd.ExecuteScalar() as string != "ok") throw new InvalidDataException();
        cmd.CommandText = "PRAGMA foreign_key_check";
        if (cmd.ExecuteScalar() != null) throw new InvalidDataException();
    }
}
