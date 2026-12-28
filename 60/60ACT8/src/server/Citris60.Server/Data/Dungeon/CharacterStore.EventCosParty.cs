using SQLitePCL;

namespace Citris60.Server;

/// <summary>s260：活动 71「COS装扮狂欢节」配置读取 + 每角色累计在线进度存储。</summary>
public sealed partial class CharacterStore
{
    internal EventCosPartyConfig ReadEventCosPartyConfigLocked()
    {
        var cfg = new EventCosPartyConfig();
        if (_db is null)
            return cfg;

        using (var rows = Prepare(
                   "SELECT online_minutes,kinds FROM dnf_event_cos_party WHERE event_type=71 LIMIT 1;"))
        {
            if (!rows.IsValid || rows.Step() != raw.SQLITE_ROW)
                return cfg;
            cfg.OnlineMinutes = (int)Math.Clamp(rows.ColInt64(0), 0, EventCosPartyRules.MaxMinutes);
            cfg.Kinds = (int)Math.Clamp(rows.ColInt64(1), 0, EventCosPartyRules.MaxKinds);
        }

        using (var counts = Prepare(
                   "SELECT count FROM dnf_event_cos_counts WHERE event_type=71 ORDER BY slot;"))
        {
            if (!counts.IsValid)
                return cfg;
            while (counts.Step() == raw.SQLITE_ROW)
            {
                if (cfg.Counts.Count >= EventCosPartyRules.MaxKinds)
                    break;
                cfg.Counts.Add((int)Math.Clamp(counts.ColInt64(0), 1, EventCosPartyRules.MaxCount));
            }
        }
        return cfg;
    }

    /// <summary>
    /// 累加一次活动 71 在线计时（会话主循环每 1 秒调用一次）：规则同活动 29 旧累计进度 —— 按墙钟差值累加，单次最多 +5 秒；
    /// 同一 stamp 内持续累计，stamp 变化（GM 重新保存活动）时进度清零重来。
    /// </summary>
    public bool AdvanceCosPartyProgress(long characterId, long stamp, out int seconds, out bool rewarded)
    {
        seconds = 0;
        rewarded = false;
        if (_db is null || characterId <= 0 || stamp <= 0)
            return false;

        lock (_mutex)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long curStamp = -1;
            int curSeconds = 0;
            int curRewarded = 0;
            long lastTick = 0;

            using (var rows = Prepare(
                "SELECT stamp,seconds,rewarded,last_tick_at FROM dnf_event_cos_progress " +
                "WHERE event_type=71 AND character_id=?1 LIMIT 1;"))
            {
                if (!rows.IsValid)
                    return false;
                rows.BindInt64(1, characterId);
                int status = rows.Step();
                if (status == raw.SQLITE_ROW)
                {
                    curStamp = rows.ColInt64(0);
                    curSeconds = (int)Math.Clamp(rows.ColInt64(1), 0, int.MaxValue);
                    curRewarded = rows.ColInt64(2) != 0 ? 1 : 0;
                    lastTick = rows.ColInt64(3);
                }
                else if (status != raw.SQLITE_DONE)
                {
                    return false;
                }
            }

            if (curStamp == stamp)
            {
                long delta = now - lastTick;
                if (delta < 0) delta = 0;
                if (delta > EventCosPartyRules.BoundaryGraceSeconds) delta = EventCosPartyRules.BoundaryGraceSeconds;
                if (delta > 0)
                    curSeconds = (int)Math.Min(int.MaxValue, (long)curSeconds + delta);
            }
            else
            {
                curStamp = stamp;
                curSeconds = 1;
                curRewarded = 0;
            }

            using var upsert = Prepare(
                "INSERT INTO dnf_event_cos_progress(event_type,character_id,stamp,seconds,rewarded,last_tick_at) " +
                "VALUES(71,?1,?2,?3,?4,?5) " +
                "ON CONFLICT(event_type,character_id) DO UPDATE SET stamp=excluded.stamp,seconds=excluded.seconds," +
                "rewarded=excluded.rewarded,last_tick_at=excluded.last_tick_at;");
            if (!upsert.IsValid)
                return false;
            upsert.BindInt64(1, characterId);
            upsert.BindInt64(2, curStamp);
            upsert.BindInt64(3, curSeconds);
            upsert.BindInt64(4, curRewarded);
            upsert.BindInt64(5, now);
            if (!upsert.StepDone())
                return false;

            seconds = curSeconds;
            rewarded = curRewarded != 0;
            return true;
        }
    }

    /// <summary>标记本轮活动 71 该角色的累计在线奖励已发（同一 round 不重复发奖）。</summary>
    public bool MarkCosPartyRewarded(long characterId, long stamp)
    {
        if (_db is null || characterId <= 0 || stamp <= 0)
            return false;
        lock (_mutex)
        {
            using var upd = Prepare(
                "UPDATE dnf_event_cos_progress SET rewarded=1 " +
                "WHERE event_type=71 AND character_id=?1 AND stamp=?2;");
            if (!upd.IsValid)
                return false;
            upd.BindInt64(1, characterId);
            upd.BindInt64(2, stamp);
            return upd.StepDone();
        }
    }
}