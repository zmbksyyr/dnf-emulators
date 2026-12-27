using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Dnf100;

/// <summary>已有存档的账号由本服 GM 统一改名、更新公会并注销旧票据；不在控制台重写角色数据。</summary>
internal static class AccountAdmin
{
    public static async Task Rename(AppPaths paths, Status status, string from, string to)
    {
        if (from == to) throw new InvalidOperationException("请输入不同的新账号。");
        if (to == AccountStore.LocalAccount || !Regex.IsMatch(to, @"\A[a-z0-9_]{2,16}\z"))
            throw new InvalidOperationException("新账号须为 2–16 位小写字母、数字或下划线，不能使用保留名。");
        if (await Task.Run(() => RenameUnbound(paths, status, from, to))) return;
        await Transfer(paths, status, "rename", new { account = from, target = to });
    }

    public static Task BindLegacy(AppPaths paths, Status status, string target, long legacyUid) =>
        Transfer(paths, status, "bind-legacy", new { account = AccountStore.LocalAccount, target, legacyUid });

    public static Task Provision(AppPaths paths, Status status) => Transfer(paths, status, "provision-accounts", new { });

    public static async Task Password(AppPaths paths, Status status, string account, string password)
    {
        if (AccountStore.CheckInput(account, password) is { } reason) throw new InvalidOperationException(reason);
        if (status.ServerPid == null && !status.Starting)
        {
            if (await Task.Run(() => new AccountStore(paths.AccountsDb).SetPassword(account, password)) is { } error)
                throw new InvalidOperationException(error);
            return;
        }
        await Transfer(paths, status, "password", new { account, password });
    }

    // 注册后没进过游戏的账号还没有存档映射，不能用角色数代替存档归属检查。
    static bool RenameUnbound(AppPaths paths, Status status, string account, string target)
    {
        if (account == AccountStore.LocalAccount) throw new InvalidOperationException("不能直接修改保留账号。");
        if (status.ServerPid != null && !status.Ready) throw new InvalidOperationException("请等服务器启动或停止完成。");
        bool players = File.Exists(paths.CharactersDb);
        if (!players && File.Exists(Path.Combine(paths.DataDir, "next-local.db")))
            throw new InvalidOperationException("请先启动服务器，完成旧存档的加载。");
        try
        {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = paths.AccountsDb, Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 3 }.ToString());
            db.Open();
            if (players)
            {
                using var attach = db.CreateCommand();
                attach.CommandText = "ATTACH DATABASE $file AS players";
                attach.Parameters.AddWithValue("$file", paths.CharactersDb);
                attach.ExecuteNonQuery();
            }
            using var tx = db.BeginTransaction();
            object? Lookup(string sql, string name)
            {
                using var cmd = db.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("$name", name);
                return cmd.ExecuteScalar();
            }
            bool Bound(string name) => players && Lookup("""
                SELECT 1 FROM players.s9a1_accounts WHERE local_key=$name
                UNION ALL SELECT 1 FROM players.s9a1_local_entry_accounts WHERE account=$name LIMIT 1
                """, name) != null;
            const string exists = "SELECT last_login IS NOT NULL FROM main.remote_accounts WHERE account=$name";
            var loggedIn = Lookup(exists, account) ?? throw new InvalidOperationException("原账号不存在，请刷新账号列表。");
            if (Lookup(exists, target) != null || Bound(target))
                throw new InvalidOperationException("新账号名已被使用，请换一个。");
            if (Bound(account)) return false;
            if (status.ServerPid != null && Convert.ToBoolean(loggedIn))
                throw new InvalidOperationException("该账号已有登录记录但还未入档，请停服后再修改。");
            using var change = db.CreateCommand();
            change.Transaction = tx;
            change.CommandText = "UPDATE main.remote_accounts SET account=$to WHERE account=$from";
            change.Parameters.AddWithValue("$from", account);
            change.Parameters.AddWithValue("$to", target);
            if (change.ExecuteNonQuery() != 1) throw new InvalidOperationException("账号已变化，请刷新后重试。");
            tx.Commit();
            return true;
        }
        catch (SqliteException ex) { throw new InvalidOperationException("账号库或存档暂不可用，请确认本服已完成初始化。", ex); }
    }

    static async Task Transfer(AppPaths paths, Status status, string action, object body)
    {
        var result = await GmAccess.Request(paths, status, "/api/transfer/" + action, body);
        if (!result.TryGetProperty("message", out _)) throw new InvalidOperationException("本机 GM 未确认修改，请刷新账号列表。");
    }
}
