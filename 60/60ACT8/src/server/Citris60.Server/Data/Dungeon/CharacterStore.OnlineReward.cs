using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// s253：活动 29「累计在线有奖活动」进度存储 —— 每个角色一行（stamp = dnf_event_log.start_time；
/// GM 每次保存/调整活动 29 都会刷新 start_time，进度随之清零重算）。
/// </summary>
public sealed partial class CharacterStore
{
    /// <summary>
    /// 累加一次在线计时（会话主循环每 1 秒调用一次）：按墙钟差值累加，单次最多 +5 秒（防止离线/卡顿期间误加）；
    /// 同一 stamp 内持续累计，stamp 变化（GM 重新保存活动）时进度清零重来。返回 false 表示读库/写库失败。
    /// </summary>
    public bool AdvanceOnlineRewardProgress(long characterId, long stamp, out int seconds, out bool rewarded)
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
                "SELECT stamp,seconds,rewarded,last_tick_at FROM dnf_event_online_progress " +
                "WHERE event_type=29 AND character_id=?1 LIMIT 1;"))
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
                if (delta > 5) delta = 5;
                if (delta > 0)
                    curSeconds = (int)Math.Min(int.MaxValue, (long)curSeconds + delta);
            }
            else
            {
                // 新一轮活动（首次进入或 GM 重新保存过活动 29）：从 0 开始，本次计时先记 1 秒
                curStamp = stamp;
                curSeconds = 1;
                curRewarded = 0;
            }

            using var upsert = Prepare(
                "INSERT INTO dnf_event_online_progress(event_type,character_id,stamp,seconds,rewarded,last_tick_at) " +
                "VALUES(29,?1,?2,?3,?4,?5) " +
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

    /// <summary>标记本轮活动该角色的累计在线奖励已发完（同一 round 不重复发奖）。</summary>
    public bool MarkOnlineRewardRewarded(long characterId, long stamp)
    {
        if (_db is null || characterId <= 0 || stamp <= 0)
            return false;
        lock (_mutex)
        {
            using var upd = Prepare(
                "UPDATE dnf_event_online_progress SET rewarded=1 " +
                "WHERE event_type=29 AND character_id=?1 AND stamp=?2;");
            if (!upd.IsValid)
                return false;
            upd.BindInt64(1, characterId);
            upd.BindInt64(2, stamp);
            return upd.StepDone();
        }
    }
}