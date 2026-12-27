using FreshRoot;
using Npgsql;

namespace TestSupport;

// 隔离测试库：每次实例化在测试用 PostgreSQL 上新建一个临时数据库，Dispose 时删除。
// 连接参数从环境变量读取（默认 127.0.0.1:5432 serve100/arad100test，维护库 postgres）：
//   FRESHROOT_TEST_DB_HOST / FRESHROOT_TEST_DB_PORT / FRESHROOT_TEST_DB_USER /
//   FRESHROOT_TEST_DB_PASSWORD / FRESHROOT_TEST_DB_MAINTENANCE
// 需要账号具备 CREATE DATABASE 权限（docker 的 POSTGRES_USER 默认是超级用户）。
public sealed class TestDatabase : IDisposable
{
    private readonly string _adminConnection;

    public string Name { get; }

    public AppConfig Cfg { get; }

    public string Root { get; }

    public FileLog Log { get; }

    public TestDatabase(string prefix = "freshroot_test")
    {
        string host = Env("FRESHROOT_TEST_DB_HOST", "127.0.0.1");
        int port = int.TryParse(Env("FRESHROOT_TEST_DB_PORT", "5432"), out var p) ? p : 5432;
        string user = Env("FRESHROOT_TEST_DB_USER", "serve100");
        string pass = Env("FRESHROOT_TEST_DB_PASSWORD", "arad100test");
        string maintenance = Env("FRESHROOT_TEST_DB_MAINTENANCE", "postgres");
        Name = prefix + "_" + Guid.NewGuid().ToString("N")[..12];
        _adminConnection = $"Host={host};Port={port};Database={maintenance};Username={user};Password={pass};Timeout=5";
        using (var c = new NpgsqlConnection(_adminConnection))
        {
            c.Open();
            using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{Name}\"", c);
            cmd.ExecuteNonQuery();
        }
        Cfg = new AppConfig();
        Cfg.Database.Host = host;
        Cfg.Database.Port = port;
        Cfg.Database.Database = Name;
        Cfg.Database.Username = user;
        Cfg.Database.Password = pass;
        Root = Path.Combine(Path.GetTempPath(), "freshroot-test-" + Name);
        Directory.CreateDirectory(Path.Combine(Root, "state"));
        Log = new FileLog(Root);
        var store = new CharStore(Cfg, Log, Root);
        var (ok, detail) = store.InitializeDb();
        if (!ok) throw new InvalidOperationException("initialize test database failed: " + detail);
        using (var c = new NpgsqlConnection(Cfg.ConnectionString))
        {
            c.Open();
            using var cmd = new NpgsqlCommand("ALTER TABLE accounts ADD COLUMN IF NOT EXISTS cera BIGINT NOT NULL DEFAULT 0", c);
            cmd.ExecuteNonQuery();
        }
    }

    public CharStore Open() => new(Cfg, Log, Root);

    public void Seed(params CharRow[] rows)
    {
        using var c = new NpgsqlConnection(Cfg.ConnectionString);
        c.Open();
        foreach (var row in rows)
        {
            using (var a = new NpgsqlCommand("INSERT INTO accounts(id,created) VALUES(@id,@created) ON CONFLICT (id) DO NOTHING", c))
            {
                a.Parameters.AddWithValue("id", row.AccountId);
                a.Parameters.AddWithValue("created", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                a.ExecuteNonQuery();
            }
            using var cmd = new NpgsqlCommand(
                "INSERT INTO characters(id,account_id,slot,name,state_json,revision) VALUES(@id,@a,@s,@n,@st,0) " +
                "ON CONFLICT (id) DO UPDATE SET account_id=EXCLUDED.account_id, slot=EXCLUDED.slot, name=EXCLUDED.name, state_json=EXCLUDED.state_json", c);
            cmd.Parameters.AddWithValue("id", row.Id);
            cmd.Parameters.AddWithValue("a", row.AccountId);
            cmd.Parameters.AddWithValue("s", row.Slot);
            cmd.Parameters.AddWithValue("n", row.Name);
            cmd.Parameters.AddWithValue("st", row.StateJson);
            cmd.ExecuteNonQuery();
        }
    }

    private static string Env(string name, string fallback)
    {
        string? v = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(v) ? fallback : v.Trim();
    }

    public void Dispose()
    {
        try
        {
            NpgsqlConnection.ClearAllPools();
            using var c = new NpgsqlConnection(_adminConnection);
            c.Open();
            using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{Name}\" WITH (FORCE)", c);
            cmd.ExecuteNonQuery();
        }
        catch
        {
        }
        try { Directory.Delete(Root, true); } catch { }
    }
}
