using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace DnfConsole;

/// <summary>
/// 直接读写服务端的账号库 Server\runtime\data\accounts.db（表结构、PBKDF2 参数与服务端 RemoteAccounts 完全一致），
/// 所以服务端没开也能注册、改密码、删账号。删除只删账号，不删角色存档。
/// </summary>
internal sealed partial class AccountStore(string databasePath)
{
    public const string LocalAccount = "local";
    const int Iterations = 100_000;

    public sealed record Row(string Account, DateTimeOffset Created, DateTimeOffset? LastLogin);

    [GeneratedRegex("^[a-z0-9_]{2,16}$")] private static partial Regex NamePattern();

    public static string? CheckInput(string account, string password)
    {
        if (!NamePattern().IsMatch(account)) return "账号需 2~16 位小写字母、数字或下划线";
        if (account == LocalAccount) return "local 是本机单机账号，不能注册";
        if (password.Length is < 4 or > 64) return "密码需 4~64 位";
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

    public List<Row> List()
    {
        var rows = new List<Row>();
        if (!File.Exists(databasePath)) return rows;
        using var db = Open(); using var c = db.CreateCommand();
        c.CommandText = "SELECT account,created,last_login FROM remote_accounts ORDER BY account";
        using var r = c.ExecuteReader();
        while (r.Read())
            rows.Add(new Row(r.GetString(0), DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(1)),
                r.IsDBNull(2) ? null : DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(2))));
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

    static byte[] Hash(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);
}
