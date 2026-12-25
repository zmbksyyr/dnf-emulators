using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Dnf100;

/// <summary>查看账号和角色时不建库、不补表。新服可能还没有存档或映射。</summary>
internal static class SaveReader
{
    public static SqliteConnection? Open(string path)
    {
        if (!File.Exists(path)) return null;
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 3
        }.ToString());
        try { db.Open(); return db; }
        catch { db.Dispose(); throw; }
    }

    public static bool HasTable(SqliteConnection db, string name)
    {
        using var c = db.CreateCommand();
        c.CommandText = "SELECT 1 FROM sqlite_schema WHERE type='table' AND name=$name";
        c.Parameters.AddWithValue("$name", name);
        return c.ExecuteScalar() != null;
    }
}

/// <summary>
/// 直接读写服务端的账号库 Server\runtime\data\accounts.db（表结构、PBKDF2 参数与服务端 RemoteAccounts 完全一致），
/// 所以服务端没开也能注册、改密码、删账号。删除只删账号，不删角色存档。
/// </summary>
internal sealed partial class AccountStore(string databasePath)
{
    public const string LocalAccount = "local";
    const int Iterations = 100_000;

    public sealed record Row(string Account, DateTimeOffset Created, DateTimeOffset? LastLogin, long? Uid, bool Registered = true);
    string PlayersPath => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(databasePath))!, "players.sqlite3");

    [GeneratedRegex("^[a-z0-9_]{2,16}$")] private static partial Regex NamePattern();

    public static string? CheckInput(string account, string password)
    {
        if (!NamePattern().IsMatch(account)) return "账号须为 2-16 位小写字母、数字或下划线";
        if (account == LocalAccount) return "local 是保留账号，请换一个";
        if (password.Length is < 4 or > 64) return "密码须为 4-64 位";
        return null;
    }

    SqliteConnection Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString());
        db.Open();
        using var c = db.CreateCommand();
        c.CommandText = """
            PRAGMA busy_timeout=3000;
            CREATE TABLE IF NOT EXISTS remote_accounts(
                account TEXT PRIMARY KEY, salt BLOB NOT NULL, hash BLOB NOT NULL, iterations INTEGER NOT NULL,
                created INTEGER NOT NULL, last_login INTEGER NULL, last_address TEXT NULL);
            """;
        c.ExecuteNonQuery();
        return db;
    }

    Dictionary<string, long> AccountIds()
    {
        var ids = new Dictionary<string, long>(StringComparer.Ordinal);
        using var db = SaveReader.Open(PlayersPath);
        if (db == null || !SaveReader.HasTable(db, "s9a1_accounts")) return ids;
        using var c = db.CreateCommand();
        c.CommandText = "SELECT local_key,native_id FROM s9a1_accounts WHERE foreign_only=0";
        using var r = c.ExecuteReader();
        while (r.Read()) ids.Add(r.GetString(0), r.GetInt64(1));
        return ids;
    }

    /// <summary>只承认明确映射给 local 的旧存档，不根据账号数或角色名猜归属。</summary>
    public (long Uid, int Count)? LegacySave()
    {
        using var db = SaveReader.Open(PlayersPath);
        if (db == null || !SaveReader.HasTable(db, "s9a1_accounts") || !SaveReader.HasTable(db, "character")) return null;
        using var c = db.CreateCommand();
        c.CommandText = """
            SELECT m.native_id, COUNT(*)
            FROM s9a1_accounts m JOIN character c ON c.account_id=m.native_id
            WHERE m.local_key=$local AND m.foreign_only=0
            GROUP BY m.native_id
            """;
        c.Parameters.AddWithValue("$local", LocalAccount);
        using var r = c.ExecuteReader();
        return r.Read() ? (r.GetInt64(0), r.GetInt32(1)) : null;
    }

    public List<Row> List()
    {
        var rows = new List<Row>();
        using var db = SaveReader.Open(databasePath);
        if (db == null || !SaveReader.HasTable(db, "remote_accounts")) return rows;
        var ids = AccountIds();
        using var c = db.CreateCommand();
        c.CommandText = "SELECT account,created,last_login FROM remote_accounts ORDER BY account";
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            string name = r.GetString(0);
            rows.Add(new Row(name, DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(1)),
                r.IsDBNull(2) ? null : DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(2)),
                ids.TryGetValue(name, out long uid) ? uid : null));
        }
        return rows;
    }

    /// <summary>管理列表按 UID 合并登录库与全部存档。仅有存档的外来身份可看，不能靠同名登录接管。</summary>
    public List<Row> Roster()
    {
        var rows = List();
        var known = rows.Where(a => a.Uid.HasValue).Select(a => a.Uid!.Value).ToHashSet();
        using var db = SaveReader.Open(PlayersPath);
        if (db == null || !SaveReader.HasTable(db, "account")) return rows;
        using var cmd = db.CreateCommand();
        cmd.CommandText = SaveReader.HasTable(db, "s9a1_accounts") ? """
            SELECT a.id, CASE WHEN m.foreign_only=0 THEN m.local_key ELSE a.name END
            FROM account a LEFT JOIN s9a1_accounts m ON m.native_id=a.id ORDER BY a.id
            """ : "SELECT id,name FROM account ORDER BY id";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var id = r.GetInt64(0);
            if (known.Add(id) && r.GetString(1) != LocalAccount)
                rows.Add(new Row(r.GetString(1), default, null, id, false));
        }
        return rows;
    }

    /// <summary>返回 null 表示成功，否则是错误提示。</summary>
    public string? Register(string account, string password)
    {
        if (CheckInput(account, password) is { } bad) return bad;
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        using var db = Open(); using var c = db.CreateCommand();
        c.CommandText = "INSERT INTO remote_accounts(account,salt,hash,iterations,created) VALUES($a,$s,$h,$i,$t) ON CONFLICT(account) DO NOTHING";
        c.Parameters.AddWithValue("$a", account); c.Parameters.AddWithValue("$s", salt); c.Parameters.AddWithValue("$h", Hash(password, salt, Iterations));
        c.Parameters.AddWithValue("$i", Iterations); c.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        return c.ExecuteNonQuery() == 1 ? null : "账号已存在";
    }

    public string? SetPassword(string account, string password)
    {
        if (CheckInput(account, password) is { } bad) return bad;
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        using var db = Open(); using var c = db.CreateCommand();
        c.CommandText = "UPDATE remote_accounts SET salt=$s,hash=$h,iterations=$i WHERE account=$a";
        c.Parameters.AddWithValue("$a", account); c.Parameters.AddWithValue("$s", salt); c.Parameters.AddWithValue("$h", Hash(password, salt, Iterations));
        c.Parameters.AddWithValue("$i", Iterations);
        return c.ExecuteNonQuery() == 1 ? null : "账号不存在";
    }

    public bool Delete(string account)
    {
        using var db = Open(); using var c = db.CreateCommand();
        c.CommandText = "DELETE FROM remote_accounts WHERE account=$a";
        c.Parameters.AddWithValue("$a", account);
        return c.ExecuteNonQuery() == 1;
    }

    /// <summary>核对密码（设默认账号时用，避免记下错误密码后进游戏才失败）。</summary>
    public bool Verify(string account, string password)
    {
        if (!File.Exists(databasePath)) return false;
        using var db = Open(); using var c = db.CreateCommand();
        c.CommandText = "SELECT salt,hash,iterations FROM remote_accounts WHERE account=$a";
        c.Parameters.AddWithValue("$a", account);
        using var r = c.ExecuteReader();
        if (!r.Read()) return false;
        var salt = (byte[])r[0]; var hash = (byte[])r[1]; int iterations = r.GetInt32(2);
        // A21 迁移来的账号存的是原来的 MD5，和服务端的认法一致
        return CryptographicOperations.FixedTimeEquals(iterations == 0 ? MD5.HashData(Encoding.UTF8.GetBytes(password)) : Hash(password, salt, iterations), hash);
    }

    static byte[] Hash(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);
}

/// <summary>只读角色存档 players.sqlite3。该文件不存在时回退旧库 next-local.db。</summary>
internal sealed class CharacterStore(string databasePath)
{
    public sealed record Character(string Account, string Name, int Job, int Level, DateTimeOffset? Created, long Id, long? Uid);

    static readonly string[] Jobs =
    [
        "鬼剑士（男）", "格斗家（女）", "神枪手（男）", "魔法师（女）", "圣职者（男）", "神枪手（女）", "暗夜使者", "格斗家（男）",
        "魔法师（男）", "黑暗武士", "缔造者", "鬼剑士（女）", "守护者", "魔枪士", "圣职者（女）", "枪剑士",
    ];

    public static string JobName(int job) => job >= 0 && job < Jobs.Length ? Jobs[job] : "职业 " + job;

    public List<Character> List()
    {
        var rows = new List<Character>();
        // 同时存在时只读当前库，避免已删除或迁移过的角色从旧库重新出现。
        string path = databasePath;
        if (!File.Exists(path) && string.Equals(Path.GetFileName(path), "players.sqlite3", StringComparison.OrdinalIgnoreCase))
            path = Path.Combine(Path.GetDirectoryName(path)!, "next-local.db");
        using var db = SaveReader.Open(path);
        if (db == null) return rows;
        using var c = db.CreateCommand();
        c.CommandText = """
            SELECT name FROM sqlite_schema WHERE type='table' AND name IN
                ('account','character','native_progress','s9a1_accounts','s9a1_local_entry_characters','local_entry_characters')
            """;
        var tables = new HashSet<string>(StringComparer.Ordinal);
        using (var schema = c.ExecuteReader())
            while (schema.Read()) tables.Add(schema.GetString(0));
        if (tables.Contains("account") && tables.Contains("character") && tables.Contains("native_progress"))
        {
            // 成品角色没有创建日期，不能把进度更新时间当作创建日期。
            bool mapped = tables.Contains("s9a1_accounts");
            string owner = mapped ? "COALESCE(m.local_key,a.name)" : "a.name";
            string mapping = mapped ? "LEFT JOIN s9a1_accounts m ON m.native_id=c.account_id" : "";
            c.CommandText = $"""
                SELECT {owner} AS account_key,c.name,c.job,COALESCE(p.level,1),NULL,c.id,c.account_id
                FROM character c JOIN account a ON a.id=c.account_id
                LEFT JOIN native_progress p ON p.character_id=c.id
                {mapping}
                ORDER BY account_key,c.slot
                """;
        }
        else
        {
            string table = tables.Contains("s9a1_local_entry_characters") ? "s9a1_local_entry_characters" : "local_entry_characters";
            if (!tables.Contains(table)) return rows;
            c.CommandText = $"SELECT account,name,job,level,created,id,NULL FROM {table} ORDER BY account,storage_slot";
        }
        using var r = c.ExecuteReader();
        while (r.Read())
            rows.Add(new Character(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3),
                r.IsDBNull(4) ? null : DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(4)), r.GetInt64(5), r.IsDBNull(6) ? null : r.GetInt64(6)));
        return rows;
    }
}
