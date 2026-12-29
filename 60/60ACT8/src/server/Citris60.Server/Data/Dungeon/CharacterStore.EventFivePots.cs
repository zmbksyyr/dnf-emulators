using SQLitePCL;

namespace Citris60.Server;

/// <summary>s260：活动 72「五罐朝贺」配置读取 + 每角色累计消耗疲劳值进度存储。</summary>
public sealed partial class CharacterStore
{
    internal EventFivePotsConfig ReadEventFivePotsConfigLocked()
    {
        var cfg = new EventFivePotsConfig();
        if (_db is null)
            return cfg;

        using var rows = Prepare(
            "SELECT fatigue_per,pot_count FROM dnf_event_five_pots WHERE event_type=72 LIMIT 1;");
        if (!rows.IsValid || rows.Step() != raw.SQLITE_ROW)
            return cfg;
        cfg.FatiguePerReward = (int)Math.Clamp(rows.ColInt64(0), 0, EventFivePotsRules.MaxFatiguePerReward);
        cfg.PotCount = (int)Math.Clamp(rows.ColInt64(1), 0, EventFivePotsRules.MaxPotCount);
        return cfg;
    }

    /// <summary>
    /// 累加一次活动 72 的疲劳消耗（由入图扣疲劳成功后调用；仅活动生效期间调用）。
    /// stamp 变化（GM 重新保存活动）时本轮累计清零重来。返回旧 rewarded_units，用于计算本次应补发几轮。
    /// </summary>
    public bool AdvanceFivePotsProgress(long characterId, long stamp, int delta, out long consumed, out long rewardedUnits)
    {
        consumed = 0;
        rewardedUnits = 0;
        if (_db is null || characterId <= 0 || stamp <= 0 || delta <= 0)
            return false;

        lock (_mutex)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long curStamp = -1;
            long curConsumed = 0;
            long curRewarded = 0;

            using (var rows = Prepare(
                "SELECT stamp,consumed,rewarded_units FROM dnf_event_five_pots_progress " +
                "WHERE event_type=72 AND character_id=?1 LIMIT 1;"))
            {
                if (!rows.IsValid)
                    return false;
                rows.BindInt64(1, characterId);
                int status = rows.Step();
                if (status == raw.SQLITE_ROW)
                {
                    curStamp = rows.ColInt64(0);
                    curConsumed = Math.Max(0, rows.ColInt64(1));
                    curRewarded = Math.Max(0, rows.ColInt64(2));
                }
                else if (status != raw.SQLITE_DONE)
                {
                    return false;
                }
            }

            if (curStamp != stamp)
            {
                curStamp = stamp;
                curConsumed = 0;
                curRewarded = 0;
            }
            curConsumed = Math.Min(int.MaxValue, curConsumed + delta);

            using var upsert = Prepare(
                "INSERT INTO dnf_event_five_pots_progress(event_type,character_id,stamp,consumed,rewarded_units,updated_at) " +
                "VALUES(72,?1,?2,?3,?4,?5) " +
                "ON CONFLICT(event_type,character_id) DO UPDATE SET stamp=excluded.stamp,consumed=excluded.consumed," +
                "rewarded_units=excluded.rewarded_units,updated_at=excluded.updated_at;");
            if (!upsert.IsValid)
                return false;
            upsert.BindInt64(1, characterId);
            upsert.BindInt64(2, curStamp);
            upsert.BindInt64(3, curConsumed);
            upsert.BindInt64(4, curRewarded);
            upsert.BindInt64(5, now);
            if (!upsert.StepDone())
                return false;

            consumed = curConsumed;
            rewardedUnits = curRewarded;
            return true;
        }
    }

    /// <summary>更新活动 72 已发放轮数（每满 X 疲劳值 = 1 轮，发完 5 罐后调用）。</summary>
    public bool MarkFivePotsUnits(long characterId, long stamp, long rewardedUnits)
    {
        if (_db is null || characterId <= 0 || stamp <= 0 || rewardedUnits < 0)
            return false;
        lock (_mutex)
        {
            using var upd = Prepare(
                "UPDATE dnf_event_five_pots_progress SET rewarded_units=?3,updated_at=?4 " +
                "WHERE event_type=72 AND character_id=?1 AND stamp=?2;");
            if (!upd.IsValid)
                return false;
            upd.BindInt64(1, characterId);
            upd.BindInt64(2, stamp);
            upd.BindInt64(3, rewardedUnits);
            upd.BindInt64(4, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            return upd.StepDone();
        }
    }
}