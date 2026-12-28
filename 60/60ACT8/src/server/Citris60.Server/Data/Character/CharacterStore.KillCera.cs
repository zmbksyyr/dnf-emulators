namespace Citris60.Server;

/// <summary>
/// 杀怪送点券（SuperDOF ACT12 的 kill_cera 玩法）的存档部分。
/// 表结构与 A12 存档完全相同：account_kill_cera(account_id 主键, day 游戏日, total 当日已送点券)。
/// </summary>
public sealed partial class CharacterStore
{
    private bool _killCeraTableReady;

    /// <summary>
    /// 给账号加点券，并计入当日已送数量；超出每日上限的部分不发。
    /// granted = 实际发放数（可能为 0），balance = 发放后的点券余额。
    /// </summary>
    public bool GrantKillCera(long accountId, long day, uint amount, uint dailyLimit, out uint granted, out uint balance)
    {
        granted = 0;
        balance = 0;
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || amount == 0 || amount > int.MaxValue)
                return false;

            if (!_killCeraTableReady)
            {
                if (!Exec("CREATE TABLE IF NOT EXISTS account_kill_cera(account_id INTEGER PRIMARY KEY,day INTEGER NOT NULL,total INTEGER NOT NULL CHECK(total>=0));"))
                    return false;
                _killCeraTableReady = true;
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            long today = 0;
            using (var read = Prepare("SELECT CASE WHEN day=?2 THEN total ELSE 0 END FROM account_kill_cera WHERE account_id=?1;"))
            {
                if (!read.IsValid) return false;
                read.BindInt64(1, accountId);
                read.BindInt64(2, day);
                if (read.StepRow())
                    today = read.ColInt64(0);
            }

            long room = Math.Max(0L, (long)dailyLimit - today);
            uint give = (uint)Math.Min(room, amount);

            using (var cera = Prepare("UPDATE accounts SET cera=cera+?2 WHERE account_id=?1 AND cera+?2 <= 2147483647 RETURNING cera;"))
            {
                if (!cera.IsValid) return false;
                cera.BindInt64(1, accountId);
                cera.BindInt64(2, give);
                if (!cera.StepRow()) return false;
                balance = cera.ColUInt(0);
                if (!cera.StepDone()) return false;
            }

            if (give > 0)
            {
                using var upsert = Prepare(
                    "INSERT INTO account_kill_cera(account_id,day,total) VALUES(?1,?2,?3) " +
                    "ON CONFLICT(account_id) DO UPDATE SET day=?2,total=?3;");
                if (!upsert.IsValid) return false;
                upsert.BindInt64(1, accountId);
                upsert.BindInt64(2, day);
                upsert.BindInt64(3, today + give);
                if (!upsert.StepDone()) return false;
            }

            if (!tx.Commit())
                return false;
            granted = give;
            return true;
        }
    }
}
