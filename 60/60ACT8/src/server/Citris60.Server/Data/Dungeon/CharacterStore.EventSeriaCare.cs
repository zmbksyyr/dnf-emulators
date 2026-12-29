using SQLitePCL;

namespace Citris60.Server;

/// <summary>s262：活动 76「赛丽亚的呵护」配置读取 + 每角色本轮在赛丽亚房间累计在线秒数。</summary>
public sealed partial class CharacterStore
{
    internal EventSeriaCareConfig ReadEventSeriaCareConfigLocked()
    {
        var cfg = new EventSeriaCareConfig();
        if (_db is null)
            return cfg;
        using var rows = Prepare(
            "SELECT minutes,black_count,white_count,red_count,blue_count,clear_count,gold_count " +
            "FROM dnf_event_seria_care WHERE event_type=76 LIMIT 1;");
        if (!rows.IsValid || rows.Step() != raw.SQLITE_ROW)
            return cfg;
        cfg.Minutes = (int)Math.Clamp(rows.ColInt64(0), 0, EventSeriaCareRules.MaxMinutes);
        for (int i = 0; i < EventSeriaCareRules.CubeItems.Length; i++)
            cfg.Counts.Add((int)Math.Clamp(rows.ColInt64(1 + i), 0, EventSeriaCareRules.MaxCount));
        return cfg;
    }

    /// <summary>
    /// 仅当角色当前在赛丽亚的房间时调用：按秒累计本轮在场在线时长（stamp 变化时本轮清零）。
    /// seconds 为累计后的秒数，rewarded 为是否已发过奖。
    /// </summary>
    public bool AdvanceSeriaCareProgress(long characterId, long stamp, out int seconds, out bool rewarded)
    {
        seconds = 0;
        rewarded = false;
        if (_db is null || characterId <= 0 || stamp <= 0)
            return false;
        lock (_mutex)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long curStamp = -1, curSeconds = 0, curRewarded = 0;
            using (var rows = Prepare(
                "SELECT stamp,seconds,rewarded FROM dnf_event_seria_care_progress " +
                "WHERE event_type=76 AND character_id=?1 LIMIT 1;"))
            {
                if (!rows.IsValid)
                    return false;
                rows.BindInt64(1, characterId);
                int status = rows.Step();
                if (status == raw.SQLITE_ROW)
                {
                    curStamp = rows.ColInt64(0);
                    curSeconds = Math.Max(0, rows.ColInt64(1));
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
                curSeconds = 0;
                curRewarded = 0;
            }
            curSeconds = Math.Min(int.MaxValue, curSeconds + 1);

            using var upsert = Prepare(
                "INSERT INTO dnf_event_seria_care_progress(event_type,character_id,stamp,seconds,rewarded,updated_at) " +
                "VALUES(76,?1,?2,?3,?4,?5) " +
                "ON CONFLICT(event_type,character_id) DO UPDATE SET stamp=excluded.stamp,seconds=excluded.seconds," +
                "rewarded=excluded.rewarded,updated_at=excluded.updated_at;");
            if (!upsert.IsValid)
                return false;
            upsert.BindInt64(1, characterId);
            upsert.BindInt64(2, curStamp);
            upsert.BindInt64(3, curSeconds);
            upsert.BindInt64(4, curRewarded);
            upsert.BindInt64(5, now);
            if (!upsert.StepDone())
                return false;

            seconds = (int)curSeconds;
            rewarded = curRewarded != 0;
            return true;
        }
    }

    public bool MarkSeriaCareRewarded(long characterId, long stamp)
    {
        if (_db is null || characterId <= 0 || stamp <= 0)
            return false;
        lock (_mutex)
        {
            using var upd = Prepare(
                "UPDATE dnf_event_seria_care_progress SET rewarded=1,updated_at=?3 " +
                "WHERE event_type=76 AND character_id=?1 AND stamp=?2;");
            if (!upd.IsValid)
                return false;
            upd.BindInt64(1, characterId);
            upd.BindInt64(2, stamp);
            upd.BindInt64(3, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            return upd.StepDone();
        }
    }
}