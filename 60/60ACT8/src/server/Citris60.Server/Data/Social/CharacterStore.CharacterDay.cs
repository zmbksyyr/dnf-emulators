using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// id=41 角色日活动抽奖登记（对应原版 DB_UpdateCharacterDay / event_1111_charac_day）。
/// 原版 updateCharacterDayEvent(this, 1) → SIG_UPDATE_CHARACTER_DAY_EVENT → DB_UpdateCharacterDay：
/// 以账号 m_id 为主键对 entries_count 累加；无行时 INSERT。本服务端按同口径落 SQLite。
/// </summary>
public sealed partial class CharacterStore
{
    /// <summary>按角色 ID 取职业（组队进本时为非队长成员补发角色日判定用）。</summary>
    public bool TryGetCharacterJob(long characterId, out byte job)
    {
        job = 0;
        if (characterId <= 0)
            return false;

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var query = Prepare("SELECT job FROM characters WHERE character_id=?1;");
            if (!query.IsValid)
                return false;
            query.BindInt64(1, characterId);
            if (!query.StepRow())
                return false;
            job = query.ColByte(0);
            return query.StepDone();
        }
    }

    public bool AddCharacterDayTicketEntry(long characterId, int count = 1)
    {
        if (characterId <= 0 || count <= 0)
            return false;

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            long accountId = 0;
            using (var owner = Prepare("SELECT account_id FROM characters WHERE character_id=?1;"))
            {
                if (!owner.IsValid)
                    return false;
                owner.BindInt64(1, characterId);
                if (!owner.StepRow())
                    return false;
                accountId = owner.ColInt64(0);
                if (!owner.StepDone())
                    return false;
            }
            if (accountId <= 0)
                return false;

            if (!Exec(
                    "CREATE TABLE IF NOT EXISTS event_1111_charac_day(" +
                    "m_id INTEGER PRIMARY KEY,entries_count INTEGER NOT NULL DEFAULT 0," +
                    "update_time TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);"))
                return false;

            using (var update = Prepare(
                "UPDATE event_1111_charac_day SET entries_count=entries_count+?2,update_time=CURRENT_TIMESTAMP WHERE m_id=?1;"))
            {
                if (!update.IsValid)
                    return false;
                update.BindInt64(1, accountId);
                update.BindInt(2, count);
                if (!update.StepDone())
                    return false;

                if (Changes() == 0)
                {
                    using var insert = Prepare(
                        "INSERT INTO event_1111_charac_day(m_id,entries_count,update_time) VALUES(?1,?2,CURRENT_TIMESTAMP);");
                    if (!insert.IsValid)
                        return false;
                    insert.BindInt64(1, accountId);
                    insert.BindInt(2, count);
                    if (!insert.StepDone())
                        return false;
                }
            }

            return tx.Commit();
        }
    }
}