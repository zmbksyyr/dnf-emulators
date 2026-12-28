using SQLitePCL;

namespace Citris60.Server;

/// <summary>s256：活动 16「一个人怕孤单」配置读取、进度累计、好友/公会成员判定、点券直充。</summary>
public sealed partial class CharacterStore
{
    /// <summary>读取活动 16 配置（dnf_event_party_clear）；无记录/表不存在返回不可用的默认配置。</summary>
    private EventPartyClearConfig ReadEventPartyClearConfigLocked()
    {
        var cfg = new EventPartyClearConfig();
        if (_db is null)
            return cfg;

        using var rows = Prepare(
            "SELECT min_companions,all_regions,regions,target_clears,reward_item_id,reward_item_count," +
            "gold_per_clear,cera_per_clear,updated_at FROM dnf_event_party_clear WHERE event_type=16 LIMIT 1;");
        if (!rows.IsValid || rows.Step() != raw.SQLITE_ROW)
            return cfg;

        cfg.MinCompanions = (int)Math.Clamp(rows.ColInt64(0), 1, EventPartyClearConfig.MaxCompanions);
        cfg.AllRegions = rows.ColInt64(1) != 0;
        cfg.Regions = EventPartyClearRules.SplitRegions(rows.ColText(2));
        cfg.TargetClears = (int)Math.Clamp(rows.ColInt64(3), 1, EventPartyClearConfig.MaxTargetClears);
        cfg.RewardItemId = (ushort)Math.Clamp(rows.ColInt64(4), 0, ushort.MaxValue);
        cfg.RewardItemCount = (int)Math.Clamp(rows.ColInt64(5), 0, EventPartyClearConfig.MaxRewardCount);
        cfg.GoldPerClear = (uint)Math.Clamp(rows.ColInt64(6), 0, EventPartyClearConfig.MaxGoldPerClear);
        cfg.CeraPerClear = (uint)Math.Clamp(rows.ColInt64(7), 0, EventPartyClearConfig.MaxCeraPerClear);
        cfg.Stamp = rows.ColInt64(8);
        if (EventPartyClearRules.ContainsAllRegions(cfg.Regions))
            cfg.AllRegions = true;
        cfg.Regions.RemoveAll(r => string.Equals(r, EventPartyClearRules.AllRegionsName, StringComparison.Ordinal));
        return cfg;
    }

    /// <summary>统计 otherCharacterIds 中有多少名是 characterId 的游戏好友（任一方向已添加）或同公会成员。</summary>
    public bool CountFriendOrGuildCompanions(long characterId, IReadOnlyList<long> otherCharacterIds, out int count)
    {
        count = 0;
        if (_db is null || characterId <= 0 || otherCharacterIds is null)
            return false;

        lock (_mutex)
        {
            using var query = Prepare(
                "SELECT CASE WHEN EXISTS(SELECT 1 FROM character_friends WHERE (character_id=?1 AND friend_id=?2) OR (character_id=?2 AND friend_id=?1)) " +
                "OR EXISTS(SELECT 1 FROM guild_members a JOIN guild_members b ON a.guild_id=b.guild_id WHERE a.character_id=?1 AND b.character_id=?2) " +
                "THEN 1 ELSE 0 END;");
            if (!query.IsValid)
                return false;
            int total = 0;
            foreach (long other in otherCharacterIds)
            {
                if (other <= 0 || other == characterId)
                    continue;
                query.Reset();
                query.BindInt64(1, characterId);
                query.BindInt64(2, other);
                int status = query.Step();
                if (status == raw.SQLITE_ROW && query.ColInt64(0) != 0)
                    total++;
                else if (status != raw.SQLITE_ROW && status != raw.SQLITE_DONE)
                    return false;
            }
            count = total;
            return true;
        }
    }

    /// <summary>
    /// 活动 16：本轮累计通关次数 +1。stamp 变化（GM 保存/调整配置）自动从 0 重新累计。
    /// claimReady = 本次累计首次达到目标次数，需要调用方尝试邮件发放一次性物品奖励。
    /// </summary>
    public bool BumpEventPartyClearProgress(long characterId, long stamp, int targetClears, out int clears, out bool claimReady)
    {
        clears = 0;
        claimReady = false;
        if (_db is null || characterId <= 0 || stamp <= 0)
            return false;

        lock (_mutex)
        {
            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            bool hasRow = false;
            long rowStamp = 0;
            int oldClears = 0;
            bool claimed = false;
            using (var read = Prepare(
                       "SELECT stamp,clears,reward_claimed FROM dnf_event_party_clear_progress WHERE event_type=16 AND character_id=?1 LIMIT 1;"))
            {
                if (!read.IsValid)
                    return false;
                read.BindInt64(1, characterId);
                int status = read.Step();
                if (status == raw.SQLITE_ROW)
                {
                    hasRow = true;
                    rowStamp = read.ColInt64(0);
                    oldClears = (int)Math.Clamp(read.ColInt64(1), 0, 1_000_000);
                    claimed = read.ColInt64(2) != 0;
                }
                else if (status != raw.SQLITE_DONE)
                {
                    return false;
                }
            }

            if (!hasRow || rowStamp != stamp)
            {
                oldClears = 0;
                claimed = false;
            }
            int nextClears = oldClears >= 1_000_000 ? 1_000_000 : oldClears + 1;
            claimReady = !claimed && nextClears >= Math.Max(1, targetClears);

            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            using (var upsert = Prepare(
                       "INSERT INTO dnf_event_party_clear_progress(event_type,character_id,stamp,clears,reward_claimed,updated_at) " +
                       "VALUES(16,?1,?2,?3,?4,?5) ON CONFLICT(event_type,character_id) DO UPDATE SET stamp=excluded.stamp," +
                       "clears=excluded.clears,reward_claimed=excluded.reward_claimed,updated_at=excluded.updated_at;"))
            {
                if (!upsert.IsValid)
                    return false;
                upsert.BindInt64(1, characterId);
                upsert.BindInt64(2, stamp);
                upsert.BindInt64(3, nextClears);
                upsert.BindInt64(4, claimed ? 1 : 0);
                upsert.BindInt64(5, now);
                if (!upsert.StepDone())
                    return false;
            }

            if (!tx.Commit())
                return false;
            clears = nextClears;
            return true;
        }
    }

    /// <summary>活动 16：一次性物品奖励邮件发送成功后标记本轮已领取，避免重复发。</summary>
    public bool MarkEventPartyClearClaimed(long characterId, long stamp, int clears)
    {
        if (_db is null || characterId <= 0 || stamp <= 0)
            return false;
        lock (_mutex)
        {
            using var update = Prepare(
                "UPDATE dnf_event_party_clear_progress SET reward_claimed=1,clears=?3,updated_at=?4 " +
                "WHERE event_type=16 AND character_id=?1 AND stamp=?2;");
            if (!update.IsValid)
                return false;
            update.BindInt64(1, characterId);
            update.BindInt64(2, stamp);
            update.BindInt64(3, Math.Max(0, clears));
            update.BindInt64(4, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            return update.StepDone();
        }
    }

    /// <summary>为账号直接增加点券（活动 16 每次通关点券奖励；不走每日上限）。</summary>
    public bool AddCera(long accountId, uint amount, out uint balance)
    {
        balance = 0;
        if (_db is null || accountId <= 0 || amount == 0 || amount > int.MaxValue)
            return true;
        lock (_mutex)
        {
            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;
            using var cera = Prepare(
                "UPDATE accounts SET cera=MIN(2147483647,cera+?2) WHERE account_id=?1 RETURNING cera;");
            if (!cera.IsValid)
                return false;
            cera.BindInt64(1, accountId);
            cera.BindInt64(2, amount);
            if (!cera.StepRow())
                return false;
            balance = cera.ColUInt(0);
            if (!cera.StepDone() || !tx.Commit())
                return false;
            return true;
        }
    }
}