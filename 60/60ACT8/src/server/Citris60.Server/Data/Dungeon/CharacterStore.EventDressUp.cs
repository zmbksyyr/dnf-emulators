using SQLitePCL;

namespace Citris60.Server;

/// <summary>s263：活动 49「开始注重打扮」—— 每角色本轮购买高级时装件数与已发奖次数。</summary>
public sealed partial class CharacterStore
{
    internal EventDressUpConfig ReadEventDressUpConfigLocked()
    {
        var cfg = new EventDressUpConfig();
        if (_db is null)
            return cfg;
        using var rows = Prepare(
            "SELECT rate_1,rate_2,rate_3,rate_4,rate_5,rate_6,rate_7 " +
            "FROM dnf_event_dress_up WHERE event_type=49 LIMIT 1;");
        if (!rows.IsValid || rows.Step() != raw.SQLITE_ROW)
            return cfg;
        cfg.Rates = [
            Math.Clamp(rows.ColInt64(0), 0, 1000) / 1000.0,
            Math.Clamp(rows.ColInt64(1), 0, 1000) / 1000.0,
            Math.Clamp(rows.ColInt64(2), 0, 1000) / 1000.0,
            Math.Clamp(rows.ColInt64(3), 0, 1000) / 1000.0,
            Math.Clamp(rows.ColInt64(4), 0, 1000) / 1000.0,
            Math.Clamp(rows.ColInt64(5), 0, 1000) / 1000.0,
            Math.Clamp(rows.ColInt64(6), 0, 1000) / 1000.0,
        ];
        return cfg;
    }

    /// <summary>
    /// 活动 49：累计本轮购买的高级时装件数，每满 2 件折算 1 次抽奖。
    /// 返回本次新增可抽奖次数；stamp 变化即新活动周期，从 0 重新计数；startOrdinal 为本次第 1 次抽奖的序号（1 起）。
    /// </summary>
    public int AdvanceDressUpProgress(long characterId, long stamp, int pieces, out int startOrdinal)
    {
        startOrdinal = 0;
        if (_db is null || characterId <= 0 || stamp <= 0 || pieces <= 0)
            return 0;
        lock (_mutex)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long purchased = 0, rewarded = 0;
            long curStamp = -1;
            bool exists = false;
            using (var rows = Prepare(
                "SELECT stamp,purchased_count,rewarded_count FROM dnf_event_dress_up_progress " +
                "WHERE event_type=49 AND character_id=?1 LIMIT 1;"))
            {
                if (!rows.IsValid)
                    return 0;
                rows.BindInt64(1, characterId);
                if (rows.Step() == raw.SQLITE_ROW)
                {
                    exists = true;
                    curStamp = rows.ColInt64(0);
                    purchased = rows.ColInt64(1);
                    rewarded = rows.ColInt64(2);
                }
            }

            if (!exists || curStamp != stamp)
            {
                purchased = 0;
                rewarded = 0;
            }

            long newPurchased = purchased + pieces;
            long totalRewards = newPurchased / EventDressUpRules.PiecesPerReward;
            int allow = (int)Math.Max(0, totalRewards - rewarded);
            if (allow <= 0)
            {
                // 仍未凑满 2 件：只更新件数
                SaveDressUpProgress(characterId, stamp, newPurchased, rewarded, now);
                return 0;
            }

            startOrdinal = (int)rewarded + 1;
            SaveDressUpProgress(characterId, stamp, newPurchased, totalRewards, now);
            return allow;
        }
    }

    private void SaveDressUpProgress(long characterId, long stamp, long purchased, long rewarded, long now)
    {
        using var upsert = Prepare(
            "INSERT INTO dnf_event_dress_up_progress(event_type,character_id,stamp,purchased_count,rewarded_count,updated_at) " +
            "VALUES(49,?1,?2,?3,?4,?5) " +
            "ON CONFLICT(event_type,character_id) DO UPDATE SET stamp=excluded.stamp," +
            "purchased_count=excluded.purchased_count,rewarded_count=excluded.rewarded_count,updated_at=excluded.updated_at;");
        if (!upsert.IsValid)
            return;
        upsert.BindInt64(1, characterId);
        upsert.BindInt64(2, stamp);
        upsert.BindInt64(3, purchased);
        upsert.BindInt64(4, rewarded);
        upsert.BindInt64(5, now);
        upsert.StepDone();
    }
}