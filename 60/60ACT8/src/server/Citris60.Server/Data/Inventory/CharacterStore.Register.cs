using System.Text.RegularExpressions;

namespace Citris60.Server;

public sealed partial class CharacterStore
{
    /// <summary>
    /// 玩家版登录器注册口调用：新建普通玩家账号（gm_enabled=0、cera=0）。
    /// 账号 2~20 位字母/数字/下划线；密码 1~32 位且不含 ? 与空格（自动登录参数分隔符）。成功返回新 account_id，失败返回 0 并写 error。
    /// </summary>
    public long RegisterPlayerAccount(string account, string password, out string error)
    {
        error = string.Empty;
        account = (account ?? string.Empty).Trim();
        if (account.Length < 2 || account.Length > 20 || !Regex.IsMatch(account, "^[A-Za-z0-9_]+$"))
        {
            error = "账号需为 2~20 位字母、数字或下划线";
            return 0;
        }
        if (password == null || password.Length < 1 || password.Length > 32 || password.IndexOf('?') >= 0 || password.IndexOf(' ') >= 0)
        {
            error = "密码长度需为 1~32 位，且不能包含 ? 或空格";
            return 0;
        }

        lock (_mutex)
        {
            if (_db is null) { error = "数据库未就绪"; return 0; }
            using var exists = Prepare("SELECT 1 FROM accounts WHERE account_name=?1 LIMIT 1;");
            if (!exists.IsValid) { error = "数据库不可用"; return 0; }
            exists.BindText(1, account);
            if (exists.StepRow()) { error = "账号已存在，请直接登录或换一个账号名"; return 0; }
        }

        if (!AccountPassword.HashAccountPassword(password, out string hashed))
        {
            error = "口令加密失败";
            return 0;
        }

        lock (_mutex)
        {
            if (_db is null) { error = "数据库未就绪"; return 0; }
            using var tx = BeginWrite();
            if (!tx.Ok) { error = "数据库写入失败"; return 0; }
            using var check = Prepare("SELECT 1 FROM accounts WHERE account_name=?1 LIMIT 1;");
            if (!check.IsValid) { error = "数据库不可用"; return 0; }
            check.BindText(1, account);
            if (check.StepRow()) { error = "账号已存在，请直接登录或换一个账号名"; return 0; }
            check.Dispose();
            using var insert = Prepare("INSERT INTO accounts(account_name,password,gm_enabled,cera) VALUES(?1,?2,0,0);");
            if (!insert.IsValid) { error = "数据库不可用"; return 0; }
            insert.BindText(1, account);
            insert.BindText(2, hashed);
            if (!insert.StepDone() || Changes() != 1) { error = "注册写入失败"; return 0; }
            long id = LastInsertRowId();
            if (!tx.Commit()) { error = "数据库提交失败"; return 0; }
            return id;
        }
    }
}