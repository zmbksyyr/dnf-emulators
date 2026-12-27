using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Dnf115;

// Called only while the server is stopped. Never run the server's DDL on the live save.
internal static class SelfRepairSave
{
    const string Save = "dnf115cn.db";
    const int Current = 83;
    const StringComparison Same = StringComparison.OrdinalIgnoreCase;
    sealed record Receipt(string Before, string After);

    // A missing directory is a new installation; an unreadable directory is not.
    static bool Present(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("存档路径包含链接，已停止。");
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    static void CheckPath(string path)
    {
        for (string? p = Path.GetFullPath(path); p != null; p = Path.GetDirectoryName(p))
            Present(p);
    }

    static bool Locate(AppPaths paths)
    {
        CheckPath(paths.DataDir);
        CheckPath(paths.ServerConfig);
        using var config = JsonDocument.Parse(File.ReadAllText(paths.ServerConfig), new JsonDocumentOptions
            { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        string? Value(string key) => config.RootElement.EnumerateObject()
            .Where(p => p.Name.Equals(key, Same)).Select(p => p.Value.GetString()).SingleOrDefault();
        string directory = Path.GetFullPath(Value("dataDirectory") ?? "../data", Path.GetDirectoryName(paths.ServerConfig)!);
        if (!Path.TrimEndingDirectorySeparator(directory).Equals(Path.GetFullPath(paths.DataDir), Same) ||
            !(Value("databaseFile") ?? Save).Equals(Save, Same))
            throw new InvalidDataException("存档位置不是标准目录，已停止自动升级，请核对配置。");
        foreach (string folder in new[] { paths.Root, paths.ServerRoot, Path.Combine(paths.Root, "data"),
                                         Path.GetDirectoryName(paths.ServerConfig)! })
            if (Present(Path.Combine(folder, Save)))
                throw new InvalidDataException("发现其他位置的存档，请先确认使用哪一份。");
        if (!Present(paths.DataDir)) return false;
        bool found = Present(paths.Database);
        foreach (string file in Directory.EnumerateFileSystemEntries(paths.DataDir))
        {
            string name = Path.GetFileName(file);
            foreach (string suffix in new[] { "-wal", "-shm", "-journal" })
                if (name.EndsWith(suffix, Same)) { name = name[..^suffix.Length]; break; }
            if (name.Equals("icon-pack.db", Same)) continue;
            if (name.Equals(Save, Same) && found) { Present(file); continue; }
            if (new[] { ".db", ".sqlite", ".sqlite3", ".db3" }.Any(ext => name.EndsWith(ext, Same)))
                throw new InvalidDataException("发现其他数据库或孤立的存档日志，已停止，请先核对存档。");
        }
        return found;
    }

    static SqliteConnection Open(string file, SqliteOpenMode mode = SqliteOpenMode.ReadOnly)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = file, Mode = mode, Cache = SqliteCacheMode.Private, Pooling = false, DefaultTimeout = 5
        }.ToString());
        try { db.Open(); Scalar(db, "PRAGMA trusted_schema=OFF"); return db; }
        catch { db.Dispose(); throw; }
    }

    static object? Scalar(SqliteConnection db, string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    static int Validate(SqliteConnection db)
    {
        if (Scalar(db, "PRAGMA integrity_check(1)") is not "ok" || Scalar(db, "PRAGMA foreign_key_check") != null)
            throw new InvalidDataException("存档完整性或关联检查失败，未执行升级。");
        int version = Convert.ToInt32(Scalar(db, """
            SELECT max(version) FROM schema_version
            HAVING min(version)=2 AND count(DISTINCT version)=max(version)-1
              AND min(typeof(version)='integer')=1
            """));
        if (version is < 72 or > Current)
            throw new InvalidDataException("无法确认存档版本；只支持完整的 72 至 83 版，请勿降级。");
        if (Convert.ToInt32(Scalar(db, """
            SELECT count(*) FROM sqlite_schema WHERE type='table' AND name IN
             ('schema_version','account','character','character_item','character_quest','login_session','character_armory_state')
            """)) != 7 || Convert.ToInt32(Scalar(db, "SELECT count(*) FROM sqlite_schema WHERE type='table'")) < 105)
            throw new InvalidDataException("存档结构不完整，已停止升级。");
        Scalar(db, "SELECT account_id,account_name FROM account LIMIT 0");
        Scalar(db, "SELECT character_id,account_id,slot,level,experience,fixed_slot FROM character LIMIT 0");
        return version;
    }

    public static bool NeedUpgrade(AppPaths paths)
    {
        if (!Locate(paths)) return false;
        using var source = Open(paths.Database);
        return Validate(source) < Current;
    }

    static bool Nonempty(string path) => Present(path) && new FileInfo(path).Length > 0;
    static string Digest(string file)
    {
        using var source = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(source));
    }

    // BackupDatabase includes committed WAL frames. Turn the copy into a standalone file.
    static void Standalone(string file, int version)
    {
        using var db = Open(file, SqliteOpenMode.ReadWrite);
        if (Scalar(db, "PRAGMA journal_mode=DELETE") is not "delete" || Validate(db) != version)
            throw new InvalidDataException("无法生成独立的完整存档。");
    }

    static void Attach(SqliteConnection db, string path, string alias)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"ATTACH DATABASE $source AS {alias}";
        cmd.Parameters.AddWithValue("$source", path);
        cmd.ExecuteNonQuery();
    }

    static List<string> Names(SqliteConnection db, string sql, int column = 0)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        using var rows = cmd.ExecuteReader();
        var names = new List<string>();
        while (rows.Read()) names.Add(rows.GetString(column));
        return names;
    }

    static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    static void VerifyMigration(string snapshot, string migrated, string reference)
    {
        using var db = Open(migrated);
        Attach(db, snapshot, "old");
        Attach(db, reference, "expected");
        if (Scalar(db, """
            SELECT t.name, c.name FROM expected.sqlite_schema t, pragma_table_info(t.name, 'expected') c
            WHERE t.type='table' AND t.name NOT LIKE 'sqlite_%'
            EXCEPT SELECT t.name, c.name FROM main.sqlite_schema t, pragma_table_info(t.name, 'main') c
            WHERE t.type='table' LIMIT 1
            """) != null)
            throw new InvalidDataException("升级后的存档缺少必要结构。");
        foreach (string table in Names(db, "SELECT name FROM old.sqlite_schema WHERE type='table' AND name NOT LIKE 'sqlite_%'"))
        {
            string t = Quote(table);
            string fields = string.Join(",", Names(db, $"PRAGMA old.table_info({t})", 1).Select(Quote));
            // Compare only pre-existing columns. Grouping also detects loss of duplicate rows.
            if (Scalar(db, $"""
                SELECT 1 FROM (
                    SELECT {fields},count(*) FROM old.{t} GROUP BY {fields}
                    EXCEPT SELECT {fields},count(*) FROM main.{t} GROUP BY {fields}
                ) LIMIT 1
                """) != null)
                throw new InvalidDataException("升级前后的存档记录不一致，已保留原档。");
        }
    }

    static void RunUpgrade(AppPaths paths, string stage)
    {
        string file = Path.Combine(paths.ServerRoot, "DnfSaveUpgrade.exe");
        CheckPath(file);
        var info = new ProcessStartInfo(file)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = paths.ServerRoot,
            ArgumentList = { stage }
        };
        using var process = Process.Start(info) ?? throw new IOException("无法启动存档升级工具。");
        if (!process.WaitForExit(600_000))
        {
            process.Kill();
            process.WaitForExit();
            throw new IOException("存档副本升级超时，未替换原档。");
        }
        if (process.ExitCode != 0) throw new InvalidDataException("存档副本升级失败，未替换原档。");
    }

    static string BackupPath(AppPaths paths, string backupDirectory)
    {
        string folder = Path.GetFullPath(Path.Combine(backupDirectory, "存档"));
        CheckPath(folder);
        if (folder.StartsWith(Path.GetFullPath(paths.DataDir) + Path.DirectorySeparatorChar, Same))
            throw new InvalidDataException("备份不能放在当前存档目录内。");
        return folder;
    }

    public static void Prepare(AppPaths paths, string backupDirectory)
    {
        if (!Locate(paths)) return;
        string backup = BackupPath(paths, backupDirectory);
        if (Present(backup)) throw new IOException("存档备份目录已存在，请使用新备份目录。");
        Directory.CreateDirectory(backup);
        string snapshot = Path.Combine(backup, Save);
        string live = paths.Database;
        string temp = Path.Combine(paths.DataDir, ".selfrepair-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string staged = Path.Combine(temp, "candidate.db");
        try
        {
            // Hold an exclusive OS handle across both copies and validation. No SQLite writer
            // can start while the migration runs. Recover WAL only on the private input copy.
            using (var original = File.Open(live, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                if (Nonempty(live + "-journal")) throw new IOException("存档有未完成的事务，需先用原版恢复。");
                string raw = Path.Combine(temp, "input.db");
                using (var output = File.Open(raw, FileMode.CreateNew)) original.CopyTo(output);
                if (Nonempty(live + "-wal")) File.Copy(live + "-wal", raw + "-wal");
                int version;
                using (var input = Open(raw, SqliteOpenMode.ReadWrite))
                {
                    version = Validate(input);
                    using var target = Open(snapshot + ".tmp", SqliteOpenMode.ReadWriteCreate);
                    input.BackupDatabase(target);
                }
                Standalone(snapshot + ".tmp", version);
                File.Move(snapshot + ".tmp", snapshot);
                if (version == Current) return;

                File.Copy(snapshot, staged);
                RunUpgrade(paths, staged);
                Standalone(staged, Current);
                VerifyMigration(snapshot, staged, Path.Combine(temp, "reference.db"));
            }

            // Do not replace a main file under a live WAL. Only checkpoint after every
            // check succeeds; an interruption here leaves a usable original database.
            if (Nonempty(live + "-wal"))
            {
                using var db = Open(live, SqliteOpenMode.ReadWrite);
                if (Convert.ToInt32(Scalar(db, "PRAGMA wal_checkpoint(TRUNCATE)")) != 0)
                    throw new IOException("旧存档仍被占用，已停止替换。");
            }
            if (Nonempty(live + "-wal") || Nonempty(live + "-journal"))
                throw new IOException("旧存档日志未合并，已停止替换。");
            string receipt = Path.Combine(backup, "migration.json");
            File.WriteAllText(receipt, JsonSerializer.Serialize(new Receipt(Digest(snapshot), Digest(staged))));
            try { File.Replace(staged, live, null); }
            catch { File.Delete(receipt); throw; }
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    public static void Restore(AppPaths paths, string backupDirectory)
    {
        string backup = BackupPath(paths, backupDirectory);
        string receipt = Path.Combine(backup, "migration.json");
        if (!Present(receipt)) return; // No swap, e.g. v83: no changes to undo.
        var expected = JsonSerializer.Deserialize<Receipt>(File.ReadAllText(receipt)) ?? throw new InvalidDataException();
        string snapshot = Path.Combine(backup, Save), live = paths.Database;
        CheckPath(live);
        if (!Present(snapshot) || Digest(snapshot) != expected.Before || Nonempty(live + "-wal") || Nonempty(live + "-journal"))
            throw new InvalidDataException("备份校验失败或存档正在使用，请停服后手动还原。");
        if (Digest(live) == expected.Before) return;
        if (Digest(live) != expected.After) throw new InvalidDataException("升级后存档已变化，请手动确认，未覆盖进度。");
        using (var db = Open(snapshot)) Validate(db);
        string staged = live + "." + Guid.NewGuid().ToString("N") + ".restore";
        try
        {
            File.Copy(snapshot, staged);
            if (Digest(staged) != expected.Before) throw new InvalidDataException("还原副本校验失败。");
            File.Replace(staged, live, null);
        }
        finally { File.Delete(staged); }
    }
}
