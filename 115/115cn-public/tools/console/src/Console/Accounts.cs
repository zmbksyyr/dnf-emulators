using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace Dnf115;

/// <summary>直接读写服务端存档 dnf115cn.db 里的账号。密码算法和服务端 AccountService 一致。</summary>
internal sealed class AccountStore(string databasePath)
{
    public sealed record Row(string Account, long Uid);
    const int Iterations = 100000;

    SqliteConnection? Open(bool write = false)
    {
        // 存档由服务端第一次启动时创建，这里不建库
        if (!File.Exists(databasePath)) return null;
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = write ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 5 }.ToString());
        try
        {
            db.Open();
            using var c = db.CreateCommand();
            c.CommandText = "SELECT count(*) FROM sqlite_schema WHERE type='table' AND name IN ('account','character')";
            if ((long)c.ExecuteScalar()! == 2) return db;
            db.Dispose();
            return null;
        }
        catch { db.Dispose(); throw; }
    }

    /// <summary>建默认号前必须确定是空库；停用账号、孤立角色、缺表均不算空库。</summary>
    public bool IsEmpty()
    {
        using var db = Open();
        if (db == null) return false;
        using var c = db.CreateCommand();
        c.CommandText = "SELECT NOT EXISTS(SELECT 1 FROM account) AND NOT EXISTS(SELECT 1 FROM character)";
        return (long)c.ExecuteScalar()! == 1;
    }

    public List<Row> List()
    {
        var rows = new List<Row>();
        using var db = Open();
        if (db == null) return rows;
        using var c = db.CreateCommand();
        c.CommandText = "SELECT account_name,account_id FROM account WHERE disabled=0 ORDER BY account_id";
        using var r = c.ExecuteReader();
        while (r.Read()) rows.Add(new Row(r.GetString(0), r.GetInt64(1)));
        return rows;
    }

    /// <summary>账号不存在返回 null，否则返回密码对不对。</summary>
    public bool? Verify(string account, string password)
    {
        using var db = Open();
        if (db == null) return null;
        using var c = db.CreateCommand();
        c.CommandText = "SELECT salt_hex,hash_hex,iterations FROM account WHERE account_name=$a";
        c.Parameters.AddWithValue("$a", account);
        using var r = c.ExecuteReader();
        if (!r.Read()) return null;
        byte[] salt = Convert.FromHexString(r.GetString(0)), hash = Convert.FromHexString(r.GetString(1));
        return CryptographicOperations.FixedTimeEquals(hash, Rfc2898DeriveBytes.Pbkdf2(password, salt, r.GetInt32(2), HashAlgorithmName.SHA256, hash.Length));
    }

    /// <summary>服主在本机重设密码，不需要原密码。</summary>
    public void SetPassword(string account, string password)
    {
        using var db = Open(write: true) ?? throw new InvalidOperationException("还没有存档。");
        using var c = db.CreateCommand();
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        c.CommandText = "UPDATE account SET salt_hex=$s,hash_hex=$h,iterations=$i WHERE account_name=$a";
        c.Parameters.AddWithValue("$a", account); c.Parameters.AddWithValue("$s", Convert.ToHexString(salt)); c.Parameters.AddWithValue("$i", Iterations);
        c.Parameters.AddWithValue("$h", Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32)));
        if (c.ExecuteNonQuery() != 1) throw new InvalidOperationException("账号不存在。");
    }

    public sealed record Character(string Name, int Job, int Level, long Id, long Uid);

    static readonly string[] Jobs =
    [
        "鬼剑士（男）", "格斗家（女）", "神枪手（男）", "魔法师（女）", "圣职者（男）", "神枪手（女）", "暗夜使者", "格斗家（男）", "魔法师（男）",
        "黑暗武士", "缔造者", "鬼剑士（女）", "守护者", "魔枪士", "圣职者（女）", "枪剑士", "弓箭手", "帝国骑士",
    ];
    public static string JobName(int job) => job >= 0 && job < Jobs.Length ? Jobs[job] : "职业 " + job;

    public List<Character> Characters()
    {
        var rows = new List<Character>();
        using var db = Open();
        if (db == null) return rows;
        using var c = db.CreateCommand();
        c.CommandText = "SELECT name,job,level,character_id,account_id FROM character ORDER BY account_id,slot";
        using var r = c.ExecuteReader();
        while (r.Read()) rows.Add(new Character(r.GetString(0), r.GetInt32(1), r.GetInt32(2), r.GetInt64(3), r.GetInt64(4)));
        return rows;
    }
}
