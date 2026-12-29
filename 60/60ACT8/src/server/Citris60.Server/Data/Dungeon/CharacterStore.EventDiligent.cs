using SQLitePCL;

namespace Citris60.Server;

/// <summary>s261：活动 73「勤劳的你」配置读取 + 每角色本轮累计完成任务进度。</summary>
public sealed partial class CharacterStore
{
    internal EventDiligentConfig ReadEventDiligentConfigLocked()
    {
        var cfg = new EventDiligentConfig();
        if (_db is null)
            return cfg;
        using var rows = Prepare(
            "SELECT need_tasks,task_mask,gold,cera FROM dnf_event_diligent WHERE event_type=73 LIMIT 1;");
        if (!rows.IsValid || rows.Step() != raw.SQLITE_ROW)
            return cfg;
        cfg.NeedTasks = (int)Math.Clamp(rows.ColInt64(0), 0, EventDiligentRules.MaxNeedTasks);
        cfg.TaskMask = (int)Math.Clamp(rows.ColInt64(1), 0, EventDiligentRules.AllMask);
        cfg.Gold = (uint)Math.Clamp(rows.ColInt64(2), 0, (long)EventDiligentRules.MaxCurrency);
        cfg.Cera = (uint)Math.Clamp(rows.ColInt64(3), 0, (long)EventDiligentRules.MaxCurrency);
        return cfg;
    }

    /// <summary>累加一次活动 73 的完成任务计数（仅活动生效期间调用）；stamp 变化时本轮清零。</summary>
    public bool AdvanceDiligentProgress(long characterId, long stamp, out long completed, out bool rewarded)
    {
        completed = 0;
        rewarded = false;
        if (_db is null || characterId <= 0 || stamp <= 0)
            return false;
        lock (_mutex)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long curStamp = -1, curCompleted = 0, curRewarded = 0;
            using (var rows = Prepare(
                "SELECT stamp,completed,rewarded FROM dnf_event_diligent_progress " +
                "WHERE event_type=73 AND character_id=?1 LIMIT 1;"))
            {
                if (!rows.IsValid)
                    return false;
                rows.BindInt64(1, characterId);
                int status = rows.Step();
                if (status == raw.SQLITE_ROW)
                {
                    curStamp = rows.ColInt64(0);
                    curCompleted = Math.Max(0, rows.ColInt64(1));
                    curRewarded = rows.ColInt64(2) != 0 ? 1 : 0;
                }
                else if (status != raw.SQLITE_DONE)
                {
                    return false;
                }
            }
            if (curStamp != stamp)
            {
                curStamp = stamp;
                curCompleted = 0;
                curRewarded = 0;
            }
            curCompleted = Math.Min(int.MaxValue, curCompleted + 1);

            using var upsert = Prepare(
                "INSERT INTO dnf_event_diligent_progress(event_type,character_id,stamp,completed,rewarded,updated_at) " +
                "VALUES(73,?1,?2,?3,?4,?5) " +
                "ON CONFLICT(event_type,character_id) DO UPDATE SET stamp=excluded.stamp,completed=excluded.completed," +
                "rewarded=excluded.rewarded,updated_at=excluded.updated_at;");
            if (!upsert.IsValid)
                return false;
            upsert.BindInt64(1, characterId);
            upsert.BindInt64(2, curStamp);
            upsert.BindInt64(3, curCompleted);
            upsert.BindInt64(4, curRewarded);
            upsert.BindInt64(5, now);
            if (!upsert.StepDone())
                return false;

            completed = curCompleted;
            rewarded = curRewarded != 0;
            return true;
        }
    }

    public bool MarkDiligentRewarded(long characterId, long stamp)
    {
        if (_db is null || characterId <= 0 || stamp <= 0)
            return false;
        lock (_mutex)
        {
            using var upd = Prepare(
                "UPDATE dnf_event_diligent_progress SET rewarded=1,updated_at=?3 " +
                "WHERE event_type=73 AND character_id=?1 AND stamp=?2;");
            if (!upd.IsValid)
                return false;
            upd.BindInt64(1, characterId);
            upd.BindInt64(2, stamp);
            upd.BindInt64(3, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            return upd.StepDone();
        }
    }
}