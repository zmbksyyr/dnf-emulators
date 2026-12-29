using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// 角色任务接取、放弃、进度更新、任务掉落发放、金币/经验/物品任务提交结算与每日重置补发（对应 C++ data/character_quests.cpp）。
/// </summary>
public sealed partial class CharacterStore
{
    public StoreItemResult GrantQuestItem(
        long characterId,
        ushort quest,
        QuestItemGrant grant,
        int limit,
        List<CharacterItem> delivered)
    {
        if (delivered is null)
            return StoreItemResult.Invalid;

        lock (_mutex)
        {
            delivered.Clear();
            if (_db is null || grant is null || limit < -1 || grant.Item.ItemKey == 0 || grant.Item.ItemCount == 0)
                return StoreItemResult.Invalid;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return StoreItemResult.DatabaseError;

            {
                using var active = Prepare("SELECT 1 FROM character_quests WHERE character_id=?1 AND quest_id=?2;");
                if (!active.IsValid)
                    return StoreItemResult.DatabaseError;
                active.BindInt64(1, characterId);
                active.BindInt(2, quest);
                if (!active.StepRow())
                    return StoreItemResult.Invalid;
            }

            if (limit >= 0)
            {
                using var count = Prepare(
                    "SELECT COALESCE(SUM(item_count),0) FROM character_items " +
                    "WHERE character_id=?1 AND item_space=?2 AND item_key=?3;");
                if (!count.IsValid)
                    return StoreItemResult.DatabaseError;
                count.BindInt64(1, characterId);
                count.BindInt(2, grant.Item.Space);
                count.BindInt64(3, grant.Item.ItemKey);
                if (!count.StepRow())
                    return StoreItemResult.DatabaseError;

                long held = count.ColInt64(0);
                if (held < 0)
                    return StoreItemResult.Invalid;

                grant.Item.ItemCount = held >= limit
                    ? 0u
                    : Math.Min(grant.Item.ItemCount, (uint)(limit - held));
            }

            var added = new List<CharacterItem>();
            var removed = new List<CharacterItem>();
            if (grant.Item.ItemCount != 0)
            {
                StoreItemResult result = TradeItemsLocked(
                    characterId, [], [], [], 0, 0, [grant], added, removed, out _, null, false);
                if (result != StoreItemResult.Ok)
                    return result;
            }

            if (!tx.Commit())
                return StoreItemResult.DatabaseError;

            delivered.AddRange(added);
            return StoreItemResult.Ok;
        }
    }

    public StoreItemResult AcceptQuest(
        long characterId,
        CharacterQuest quest,
        bool repeatable,
        IReadOnlyList<QuestItemGrant> supplies,
        List<CharacterItem> supplied)
    {
        if (supplies is null || supplied is null)
            return StoreItemResult.Invalid;

        lock (_mutex)
        {
            supplied.Clear();
            if (_db is null || characterId <= 0 || quest.Id == 0 || quest.Id == ushort.MaxValue)
                return StoreItemResult.Invalid;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return StoreItemResult.DatabaseError;

            using (var insert = Prepare(
                "INSERT INTO character_quests(character_id,quest_id,progress) " +
                "SELECT ?1,?2,?3 WHERE (SELECT COUNT(*) FROM character_quests WHERE character_id=?1)<10 " +
                "AND NOT EXISTS(SELECT 1 FROM character_quests WHERE character_id=?1 AND quest_id=?2) " +
                "AND (?4<>0 OR NOT EXISTS(SELECT 1 FROM character_completed_quests WHERE character_id=?1 AND quest_id=?2));"))
            {
                if (!insert.IsValid)
                    return StoreItemResult.DatabaseError;
                insert.BindInt64(1, characterId);
                insert.BindInt(2, quest.Id);
                insert.BindInt64(3, quest.Progress);
                insert.BindInt(4, repeatable ? 1 : 0);
                if (!insert.StepDone())
                    return StoreItemResult.DatabaseError;
                if (Changes() != 1)
                    return StoreItemResult.Invalid;
            }

            var missing = new List<QuestItemGrant>();
            var remainingHeld = new Dictionary<uint, long>();
            foreach (QuestItemGrant supply in supplies)
            {
                if (supply is null || supply.Item.Space != 0 || supply.Item.ItemKey == 0 || supply.Item.ItemCount == 0)
                    return StoreItemResult.Invalid;

                if (!remainingHeld.TryGetValue(supply.Item.ItemKey, out long heldAmount))
                {
                    using var held = Prepare(
                        "SELECT COALESCE(SUM(item_count),0) FROM character_items " +
                        "WHERE character_id=?1 AND item_space=0 AND item_key=?2 AND slot_index>=3;");
                    if (!held.IsValid)
                        return StoreItemResult.DatabaseError;
                    held.BindInt64(1, characterId);
                    held.BindInt64(2, supply.Item.ItemKey);
                    if (!held.StepRow())
                        return StoreItemResult.DatabaseError;

                    heldAmount = held.ColInt64(0);
                    if (heldAmount < 0)
                        return StoreItemResult.Invalid;

                    remainingHeld[supply.Item.ItemKey] = heldAmount;
                }

                uint covered = (uint)Math.Min(heldAmount, supply.Item.ItemCount);
                remainingHeld[supply.Item.ItemKey] = heldAmount - covered;
                if (covered == supply.Item.ItemCount)
                    continue;

                QuestItemGrant grant = supply.Clone();
                grant.Item.ItemCount -= covered;
                missing.Add(grant);
            }

            var delivered = new List<CharacterItem>();
            var consumed = new List<CharacterItem>();
            StoreItemResult tradeResult = TradeItemsLocked(
                characterId, [], [], [], 0, 0, missing, delivered, consumed, out _, null, false);
            if (tradeResult != StoreItemResult.Ok)
                return tradeResult;

            var finalSlots = new SortedDictionary<uint, CharacterItem>();
            foreach (CharacterItem rawItem in delivered)
            {
                CharacterItem item = rawItem.Clone();
                using var current = Prepare(
                    "SELECT item_count FROM character_items " +
                    "WHERE character_id=?1 AND item_space=0 AND slot_index=?2 AND item_key=?3;");
                if (!current.IsValid)
                    return StoreItemResult.DatabaseError;
                current.BindInt64(1, characterId);
                current.BindInt64(2, item.SlotIndex);
                current.BindInt64(3, item.ItemKey);
                if (!current.StepRow())
                    return StoreItemResult.DatabaseError;

                item.ItemCount = current.ColUInt(0);
                finalSlots[item.SlotIndex] = item;
            }

            if (finalSlots.Count > byte.MaxValue)
                return StoreItemResult.Full;
            if (!tx.Commit())
                return StoreItemResult.DatabaseError;

            foreach (CharacterItem item in finalSlots.Values)
                supplied.Add(item);

            return StoreItemResult.Ok;
        }
    }

    public bool AbandonQuest(long characterId, ushort questId)
    {
        lock (_mutex)
        {
            if (_db is null || characterId <= 0)
                return false;

            using var remove = Prepare("DELETE FROM character_quests WHERE character_id=?1 AND quest_id=?2;");
            if (!remove.IsValid)
                return false;
            remove.BindInt64(1, characterId);
            remove.BindInt(2, questId);
            return remove.StepDone() && Changes() == 1;
        }
    }

    public bool SetQuestProgress(long characterId, ushort questId, uint expected, uint progress)
    {
        lock (_mutex)
        {
            if (_db is null || characterId <= 0)
                return false;

            using var update = Prepare(
                "UPDATE character_quests SET progress=?4 WHERE character_id=?1 AND quest_id=?2 AND progress=?3;");
            if (!update.IsValid)
                return false;
            update.BindInt64(1, characterId);
            update.BindInt(2, questId);
            update.BindInt64(3, expected);
            update.BindInt64(4, progress);
            return update.StepDone() && Changes() == 1;
        }
    }

    /// <summary>
    /// 玩家快捷指令 //hirokun：在角色全空间（背包/穿戴/仓库等）均未持有该道具时原子发放唯一物品。
    /// </summary>
    public StoreItemResult GrantUniqueItem(
        long characterId,
        QuestItemGrant grant,
        List<CharacterItem> delivered,
        out bool alreadyOwned)
    {
        alreadyOwned = false;
        if (delivered is null || grant is null || characterId <= 0 || grant.Item.ItemKey == 0 || grant.Item.ItemCount == 0)
            return StoreItemResult.Invalid;

        lock (_mutex)
        {
            delivered.Clear();
            if (_db is null)
                return StoreItemResult.DatabaseError;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return StoreItemResult.DatabaseError;

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using (var check = Prepare(
                "SELECT 1 FROM character_items WHERE character_id=?1 AND item_key=?2 " +
                "AND (expires_at=0 OR expires_at>?3) LIMIT 1;"))
            {
                if (!check.IsValid)
                    return StoreItemResult.DatabaseError;
                check.BindInt64(1, characterId);
                check.BindInt64(2, grant.Item.ItemKey);
                check.BindInt64(3, now);
                if (check.StepRow())
                {
                    alreadyOwned = true;
                    return StoreItemResult.Invalid;
                }
            }

            var added = new List<CharacterItem>();
            var removed = new List<CharacterItem>();
            StoreItemResult result = TradeItemsLocked(
                characterId, [], [], [], 0, 0, [grant], added, removed, out _, null, false);
            if (result != StoreItemResult.Ok)
                return result;

            if (!tx.Commit())
                return StoreItemResult.DatabaseError;

            delivered.AddRange(added);
            return StoreItemResult.Ok;
        }
    }

    /// <summary>
    /// 玩家快捷指令 //mscp：单任务事务级补齐收集类任务缺额（含金币 id=0、决斗胜点 id=2 与主背包物品）；
    /// 若背包满或超出上限，整笔事务回滚，不产生任何部分发放。
    /// </summary>
    public StoreItemResult SupplyQuestProofs(
        long characterId,
        IReadOnlyList<(uint Id, ulong TargetTotal)> targets,
        Func<uint, uint, List<QuestItemGrant>?> buildGrants,
        out uint newGold,
        out uint newWinPoints,
        out bool currencyChanged,
        List<CharacterItem> delivered)
    {
        newGold = 0;
        newWinPoints = 0;
        currencyChanged = false;
        if (delivered is null || targets is null || buildGrants is null || characterId <= 0)
            return StoreItemResult.Invalid;

        lock (_mutex)
        {
            delivered.Clear();
            if (_db is null)
                return StoreItemResult.DatabaseError;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return StoreItemResult.DatabaseError;

            uint currentGold;
            uint currentWinPoints;
            using (var read = Prepare("SELECT gold,win_points FROM characters WHERE character_id=?1;"))
            {
                if (!read.IsValid)
                    return StoreItemResult.DatabaseError;
                read.BindInt64(1, characterId);
                if (!read.StepRow())
                    return StoreItemResult.Invalid;
                currentGold = read.ColUInt(0);
                currentWinPoints = read.ColUInt(1);
                if (!read.StepDone())
                    return StoreItemResult.DatabaseError;
            }

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var grants = new List<QuestItemGrant>();
            bool changedCurrency = false;

            foreach ((uint id, ulong targetTotal) in targets)
            {
                if (targetTotal == 0)
                    continue;

                if (id == 0)
                {
                    if (targetTotal > int.MaxValue)
                        return StoreItemResult.Invalid;
                    if (currentGold < targetTotal)
                    {
                        using var upd = Prepare(
                            "UPDATE characters SET gold=?2,updated_at=CURRENT_TIMESTAMP WHERE character_id=?1;");
                        if (!upd.IsValid)
                            return StoreItemResult.DatabaseError;
                        upd.BindInt64(1, characterId);
                        upd.BindInt64(2, (long)targetTotal);
                        if (!upd.StepDone() || Changes() != 1)
                            return StoreItemResult.DatabaseError;
                        currentGold = (uint)targetTotal;
                        changedCurrency = true;
                    }
                    continue;
                }

                if (id == 2)
                {
                    if (targetTotal > int.MaxValue)
                        return StoreItemResult.Invalid;
                    if (currentWinPoints < targetTotal)
                    {
                        using var upd = Prepare(
                            "UPDATE characters SET win_points=?2,updated_at=CURRENT_TIMESTAMP WHERE character_id=?1;");
                        if (!upd.IsValid)
                            return StoreItemResult.DatabaseError;
                        upd.BindInt64(1, characterId);
                        upd.BindInt64(2, (long)targetTotal);
                        if (!upd.StepDone() || Changes() != 1)
                            return StoreItemResult.DatabaseError;
                        currentWinPoints = (uint)targetTotal;
                        changedCurrency = true;
                    }
                    continue;
                }

                long held;
                using (var heldStmt = Prepare(
                    "SELECT COALESCE(SUM(item_count),0) FROM character_items " +
                    "WHERE character_id=?1 AND item_space=0 AND slot_index>=3 AND item_key=?2 " +
                    "AND (expires_at=0 OR expires_at>?3);"))
                {
                    if (!heldStmt.IsValid)
                        return StoreItemResult.DatabaseError;
                    heldStmt.BindInt64(1, characterId);
                    heldStmt.BindInt64(2, id);
                    heldStmt.BindInt64(3, now);
                    if (!heldStmt.StepRow())
                        return StoreItemResult.DatabaseError;
                    held = heldStmt.ColInt64(0);
                    if (held < 0)
                        return StoreItemResult.Invalid;
                }

                if ((ulong)held >= targetTotal)
                    continue;

                ulong missing = targetTotal - (ulong)held;
                if (missing > uint.MaxValue)
                    return StoreItemResult.Invalid;

                List<QuestItemGrant>? itemGrants = buildGrants(id, (uint)missing);
                if (itemGrants is null || itemGrants.Count == 0)
                    return StoreItemResult.Invalid;

                grants.AddRange(itemGrants);
            }

            var added = new List<CharacterItem>();
            var removed = new List<CharacterItem>();
            if (grants.Count > 0)
            {
                StoreItemResult tradeResult = TradeItemsLocked(
                    characterId, [], [], [], 0, 0, grants, added, removed, out _, null, false);
                if (tradeResult != StoreItemResult.Ok)
                    return tradeResult;
            }

            if (!tx.Commit())
                return StoreItemResult.DatabaseError;

            newGold = currentGold;
            newWinPoints = currentWinPoints;
            currencyChanged = changedCurrency;
            delivered.AddRange(added);
            return StoreItemResult.Ok;
        }
    }

    public List<ushort> CompletedQuests(long characterId)
    {
        var result = new List<ushort>();
        lock (_mutex)
        {
            if (_db is null)
                return result;

            using var query = Prepare(
                "SELECT quest_id FROM character_completed_quests WHERE character_id=?1 ORDER BY quest_id;");
            if (!query.IsValid)
                return result;
            query.BindInt64(1, characterId);
            while (query.StepRow())
                result.Add(query.ColUShort(0));

            return result;
        }
    }

    public bool RefreshDailyQuests(long characterId, long day, IReadOnlyList<ushort> dailyIds, out bool refreshed)
    {
        refreshed = false;
        if (dailyIds is null)
            return false;

        lock (_mutex)
        {
            if (_db is null || characterId <= 0 || day < 0)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            bool exists;
            long previous;
            {
                using var read = Prepare("SELECT quest_day FROM character_daily_refresh WHERE character_id=?1;");
                if (!read.IsValid)
                    return false;
                read.BindInt64(1, characterId);
                int status = read.Step();
                if (status != raw.SQLITE_ROW && status != raw.SQLITE_DONE)
                    return false;

                exists = status == raw.SQLITE_ROW;
                previous = exists ? read.ColInt64(0) : day;
            }

            if (exists && day <= previous)
                return tx.Commit();

            if (exists)
            {
                using var clear = Prepare(
                    "DELETE FROM character_completed_quests WHERE character_id=?1 AND quest_id=?2;");
                if (!clear.IsValid)
                    return false;

                foreach (ushort id in dailyIds)
                {
                    clear.Reset();
                    clear.BindInt64(1, characterId);
                    clear.BindInt(2, id);
                    if (!clear.StepDone())
                        return false;
                }
            }

            using (var stamp = Prepare(
                "INSERT INTO character_daily_refresh(character_id,quest_day) VALUES(?1,?2) " +
                "ON CONFLICT(character_id) DO UPDATE SET quest_day=excluded.quest_day;"))
            {
                if (!stamp.IsValid)
                    return false;
                stamp.BindInt64(1, characterId);
                stamp.BindInt64(2, day);
                if (!stamp.StepDone() || !tx.Commit())
                    return false;
            }

            refreshed = exists;
            return true;
        }
    }

    public bool RefillDailyItem(
        long characterId,
        long day,
        QuestItemGrant grant,
        List<CharacterItem> changed,
        bool replace = false)
    {
        if (changed is null)
            return false;

        lock (_mutex)
        {
            changed.Clear();
            if (_db is null || grant is null || characterId <= 0 || day < 0 ||
                !grant.Stackable || grant.Item.ItemKey == 0 ||
                (!replace && grant.Item.ItemCount == 0) ||
                grant.Item.ItemCount > grant.StackLimit)
            {
                return false;
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            {
                using var prior = Prepare(
                    "SELECT refresh_day FROM character_daily_items WHERE character_id=?1 AND item_id=?2;");
                if (!prior.IsValid)
                    return false;
                prior.BindInt64(1, characterId);
                prior.BindInt64(2, grant.Item.ItemKey);
                int status = prior.Step();
                if (status != raw.SQLITE_ROW && status != raw.SQLITE_DONE)
                    return false;

                bool already = status == raw.SQLITE_ROW && prior.ColInt64(0) >= day;
                if (already)
                    return tx.Commit();
            }

            bool quickSlots = grant.Item.Space == 0 && grant.Begin == 41;
            long owned;
            {
                using var total = Prepare(
                    "SELECT COALESCE(SUM(item_count),0) FROM character_items " +
                    "WHERE character_id=?1 AND item_key=?2 AND item_space=?3 " +
                    "AND (slot_index BETWEEN ?4 AND ?5 OR (?6 AND slot_index BETWEEN 3 AND 8));");
                if (!total.IsValid)
                    return false;
                total.BindInt64(1, characterId);
                total.BindInt64(2, grant.Item.ItemKey);
                total.BindInt(3, grant.Item.Space);
                total.BindInt64(4, grant.Begin);
                total.BindInt64(5, grant.End);
                total.BindInt(6, quickSlots ? 1 : 0);
                if (!total.StepRow())
                    return false;
                owned = total.ColInt64(0);
            }

            var updates = new List<CharacterItem>();
            if (replace && owned != grant.Item.ItemCount)
            {
                using (var slots = Prepare(
                    "SELECT slot_index FROM character_items WHERE character_id=?1 AND item_key=?2 " +
                    "AND item_space=?3 AND (slot_index BETWEEN ?4 AND ?5 OR (?6 AND slot_index BETWEEN 3 AND 8));"))
                {
                    if (!slots.IsValid)
                        return false;
                    slots.BindInt64(1, characterId);
                    slots.BindInt64(2, grant.Item.ItemKey);
                    slots.BindInt(3, grant.Item.Space);
                    slots.BindInt64(4, grant.Begin);
                    slots.BindInt64(5, grant.End);
                    slots.BindInt(6, quickSlots ? 1 : 0);

                    int next;
                    while ((next = slots.Step()) == raw.SQLITE_ROW)
                    {
                        updates.Add(new CharacterItem
                        {
                            Space = grant.Item.Space,
                            ItemCount = 0,
                            SlotIndex = slots.ColUInt(0),
                        });
                    }
                    if (next != raw.SQLITE_DONE)
                        return false;
                }

                using var remove = Prepare(
                    "DELETE FROM character_items WHERE character_id=?1 AND item_space=?2 AND slot_index=?3;");
                if (!remove.IsValid)
                    return false;
                foreach (CharacterItem item in updates)
                {
                    remove.Reset();
                    remove.BindInt64(1, characterId);
                    remove.BindInt(2, item.Space);
                    remove.BindInt64(3, item.SlotIndex);
                    if (!remove.StepDone())
                        return false;
                }
                owned = 0;
            }

            if (owned < grant.Item.ItemCount)
            {
                CharacterItem item = grant.Item.Clone();
                item.ItemCount -= (uint)owned;
                if (StoreItemLocked(
                        characterId,
                        item,
                        grant.Begin,
                        grant.End,
                        true,
                        grant.StackLimit,
                        out uint storedSlot,
                        quickSlots ? 3u : 1u,
                        quickSlots ? 8u : 0u) != StoreItemResult.Ok)
                {
                    return false;
                }
                item.SlotIndex = storedSlot;

                using (var quantity = Prepare(
                    "SELECT item_count FROM character_items WHERE character_id=?1 AND item_space=?2 AND slot_index=?3;"))
                {
                    if (!quantity.IsValid)
                        return false;
                    quantity.BindInt64(1, characterId);
                    quantity.BindInt(2, item.Space);
                    quantity.BindInt64(3, item.SlotIndex);
                    if (!quantity.StepRow())
                        return false;
                    item.ItemCount = quantity.ColUInt(0);
                }

                updates.Add(item);
            }

            using (var stamp = Prepare(
                "INSERT INTO character_daily_items(character_id,item_id,refresh_day) VALUES(?1,?2,?3) " +
                "ON CONFLICT(character_id,item_id) DO UPDATE SET refresh_day=excluded.refresh_day;"))
            {
                if (!stamp.IsValid)
                    return false;
                stamp.BindInt64(1, characterId);
                stamp.BindInt64(2, grant.Item.ItemKey);
                stamp.BindInt64(3, day);
                if (!stamp.StepDone() || !tx.Commit())
                    return false;
            }

            changed.AddRange(updates);
            return true;
        }
    }

    public bool FinishGoldQuest(long characterId, ushort questId, uint gold, out uint balance)
    {
        lock (_mutex)
        {
            return FinishGoldQuestLocked(characterId, questId, gold, 0, [], out balance);
        }
    }

    public bool FinishGoldExperienceQuest(
        long characterId,
        ushort questId,
        uint gold,
        uint experience,
        IReadOnlyList<uint> thresholds,
        out uint balance)
    {
        lock (_mutex)
        {
            return FinishGoldQuestLocked(characterId, questId, gold, experience, thresholds, out balance);
        }
    }

    internal bool FinishGoldQuestLocked(
        long characterId,
        ushort questId,
        uint gold,
        uint experience,
        IReadOnlyList<uint> thresholds,
        out uint balance)
    {
        balance = 0;
        if (_db is null || characterId <= 0 || thresholds is null)
            return false;

        using var sp = Savepoint("finish_quest");
        if (!sp.Ok)
            return false;

        using (var finish = Prepare(
            "INSERT INTO character_completed_quests(character_id,quest_id) " +
            "SELECT character_id,quest_id FROM character_quests WHERE character_id=?1 AND quest_id=?2 AND progress=0;"))
        {
            if (!finish.IsValid)
                return false;
            finish.BindInt64(1, characterId);
            finish.BindInt(2, questId);
            if (!finish.StepDone() || Changes() != 1)
                return false;
        }

        uint updated;
        using (var reward = Prepare(
            "UPDATE characters SET gold=gold+?2 WHERE character_id=?1 AND gold+?2<=4294967295 RETURNING gold;"))
        {
            if (!reward.IsValid)
                return false;
            reward.BindInt64(1, characterId);
            reward.BindInt64(2, gold);
            if (!reward.StepRow())
                return false;
            updated = reward.ColUInt(0);
            if (!reward.StepDone())
                return false;
        }

        if (experience != 0 && !AddExperienceLocked(characterId, experience, out _, thresholds, out _))
            return false;

        using (var remove = Prepare("DELETE FROM character_quests WHERE character_id=?1 AND quest_id=?2;"))
        {
            if (!remove.IsValid)
                return false;
            remove.BindInt64(1, characterId);
            remove.BindInt(2, questId);
            if (!remove.StepDone() || Changes() != 1 || !sp.Release())
                return false;
        }

        balance = updated;
        return true;
    }

    public bool FinishItemQuest(
        long characterId,
        ushort questId,
        uint gold,
        uint experience,
        IReadOnlyList<uint> thresholds,
        IReadOnlyList<(uint ItemId, uint Count)> consume,
        IReadOnlyList<QuestItemGrant> grants,
        List<CharacterItem> granted,
        List<CharacterItem> consumed,
        out uint balance,
        bool repeatable = false,
        QuestCareerChange? career = null,
        long gmAccountId = 0)
        => FinishItemQuest(
            characterId,
            questId,
            gold,
            experience,
            thresholds,
            consume,
            grants,
            granted,
            consumed,
            out balance,
            repeatable,
            career,
            gmAccountId,
            out _);

    public bool FinishItemQuest(
        long characterId,
        ushort questId,
        uint gold,
        uint experience,
        IReadOnlyList<uint> thresholds,
        IReadOnlyList<(uint ItemId, uint Count)> consume,
        IReadOnlyList<QuestItemGrant> grants,
        List<CharacterItem> granted,
        List<CharacterItem> consumed,
        out uint balance,
        bool repeatable,
        QuestCareerChange? career,
        long gmAccountId,
        out StoreItemResult rewardResult)
    {
        balance = 0;
        rewardResult = StoreItemResult.Invalid;
        if (thresholds is null || consume is null || grants is null || granted is null || consumed is null)
            return false;

        lock (_mutex)
        {
            granted.Clear();
            consumed.Clear();
            if (_db is null || characterId <= 0)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            if (gmAccountId != 0)
            {
                using (var owner = Prepare(
                    "SELECT 1 FROM characters c JOIN accounts a ON a.account_id=c.account_id " +
                    "WHERE c.character_id=?1 AND c.account_id=?2 AND a.gm_enabled=1 " +
                    "AND NOT EXISTS(SELECT 1 FROM character_completed_quests WHERE character_id=?1 AND quest_id=?3);"))
                {
                    if (!owner.IsValid)
                        return false;
                    owner.BindInt64(1, characterId);
                    owner.BindInt64(2, gmAccountId);
                    owner.BindInt(3, questId);
                    if (!owner.StepRow())
                        return false;
                }

                using var prepare = Prepare(
                    "INSERT INTO character_quests(character_id,quest_id,progress) VALUES(?1,?2,0) " +
                    "ON CONFLICT(character_id,quest_id) DO UPDATE SET progress=0;");
                if (!prepare.IsValid)
                    return false;
                prepare.BindInt64(1, characterId);
                prepare.BindInt(2, questId);
                if (!prepare.StepDone())
                    return false;
            }

            var removed = new List<CharacterItem>();
            // PVF seeking target 0 代表金币，2 代表胜点；必须在发奖前先扣除提交消耗，防任务自付成本。
            ulong requiredGold = 0;
            ulong requiredPoints = 0;
            foreach ((uint itemId, uint count) in consume)
            {
                if (count == 0)
                    return false;
                if (itemId == 0)
                    requiredGold += count;
                if (itemId == 2)
                    requiredPoints += count;
                if (requiredGold > uint.MaxValue || requiredPoints > uint.MaxValue)
                    return false;
            }

            if (requiredGold != 0)
            {
                using var debit = Prepare(
                    "UPDATE characters SET gold=gold-?2 WHERE character_id=?1 AND gold>=?2;");
                if (!debit.IsValid)
                    return false;
                debit.BindInt64(1, characterId);
                debit.BindInt64(2, (long)requiredGold);
                if (!debit.StepDone() || Changes() != 1)
                    return false;

                removed.Add(new CharacterItem
                {
                    ItemCount = (uint)requiredGold,
                });
            }

            if (requiredPoints != 0)
            {
                using var debit = Prepare(
                    "UPDATE characters SET win_points=win_points-?2 WHERE character_id=?1 AND win_points>=?2;");
                if (!debit.IsValid)
                    return false;
                debit.BindInt64(1, characterId);
                debit.BindInt64(2, (long)requiredPoints);
                if (!debit.StepDone() || Changes() != 1)
                    return false;

                removed.Add(new CharacterItem
                {
                    SlotIndex = 2,
                    ItemKey = 2,
                    ItemCount = (uint)requiredPoints,
                });
            }

            bool ClearRepeatCompletion()
            {
                if (!repeatable)
                    return true;
                using var clear = Prepare(
                    "DELETE FROM character_completed_quests WHERE character_id=?1 AND quest_id=?2;");
                if (!clear.IsValid)
                    return false;
                clear.BindInt64(1, characterId);
                clear.BindInt(2, questId);
                return clear.StepDone();
            }

            if (!ClearRepeatCompletion())
                return false;
            if (!FinishGoldQuestLocked(characterId, questId, gold, experience, thresholds, out uint updatedBalance))
                return false;
            if (!ClearRepeatCompletion())
                return false;

            if (career is not null)
            {
                if (career.RewardType == 20)
                {
                    if (!ApplyExpertJobLocked(characterId, career))
                        return false;
                }
                else if (career.RewardType == 2)
                {
                    if (!ApplyAwakeningLocked(characterId, career))
                        return false;
                }
                else if (career.RewardType != 1 ||
                         career.TargetGrow == 0 || career.TargetGrow > 4 ||
                         career.PreviousGrow != 0 ||
                         !ResetCharacterSkillsLocked(
                             career.AccountId,
                             characterId,
                             career.Job,
                             career.PreviousGrow,
                             career.Skills,
                             thresholds,
                             null,
                             career.TargetGrow))
                {
                    return false;
                }
            }

            foreach ((uint itemId, uint requiredCount) in consume)
            {
                if (itemId == 0 || itemId == 2)
                    continue;

                var slots = new List<(uint Slot, uint Count)>();
                {
                    using var query = Prepare(
                        "SELECT slot_index,item_count FROM character_items " +
                        "WHERE character_id=?1 AND item_key=?2 AND item_space=0 AND slot_index>=3 ORDER BY slot_index;");
                    if (!query.IsValid)
                        return false;
                    query.BindInt64(1, characterId);
                    query.BindInt64(2, itemId);

                    int status;
                    while ((status = query.Step()) == raw.SQLITE_ROW)
                    {
                        slots.Add((query.ColUInt(0), query.ColUInt(1)));
                    }
                    if (status != raw.SQLITE_DONE)
                        return false;
                }

                uint remaining = requiredCount;
                foreach ((uint slotIndex, uint slotCount) in slots)
                {
                    if (remaining == 0)
                        break;
                    uint take = Math.Min(remaining, slotCount);
                    if (take == 0)
                        continue;
                    if (removed.Count >= byte.MaxValue)
                        return false;

                    using var update = Prepare(
                        "UPDATE character_items SET item_count=item_count-?3 " +
                        "WHERE character_id=?1 AND slot_index=?2 AND item_space=0 AND item_count>=?3;");
                    if (!update.IsValid)
                        return false;
                    update.BindInt64(1, characterId);
                    update.BindInt64(2, slotIndex);
                    update.BindInt64(3, take);
                    if (!update.StepDone() || Changes() != 1)
                        return false;

                    remaining -= take;
                    removed.Add(new CharacterItem
                    {
                        SlotIndex = slotIndex,
                        ItemKey = itemId,
                        ItemCount = take,
                    });
                }

                if (remaining != 0)
                    return false;
            }

            using (var removeZero = Prepare(
                "DELETE FROM character_items WHERE character_id=?1 AND item_space=0 AND item_count=0;"))
            {
                if (!removeZero.IsValid)
                    return false;
                removeZero.BindInt64(1, characterId);
                if (!removeZero.StepDone())
                    return false;
            }

            var delivered = new List<CharacterItem>();
            foreach (QuestItemGrant grant in grants)
            {
                if (grant is null)
                    return false;
                uint remaining = grant.Item.ItemCount;
                if (remaining == 0 || grant.StackLimit == 0 || grant.Item.ItemKey == 0)
                    return false;

                while (remaining != 0)
                {
                    if (delivered.Count >= 254)
                        return false;

                    CharacterItem item = grant.Item.Clone();
                    uint count = grant.Stackable ? Math.Min(remaining, grant.StackLimit) : 1u;
                    if (grant.Stackable)
                    {
                        using var partial = Prepare(
                            "SELECT MIN(?4-item_count) FROM character_items WHERE character_id=?1 " +
                            "AND item_key=?2 AND item_space=?3 AND item_count>0 AND item_count<?4 " +
                            "AND (slot_index BETWEEN ?5 AND ?6 OR slot_index BETWEEN ?12 AND ?13) " +
                            "AND durability=?7 AND enhance_type=?8 AND enhance_value=?9 AND sealed=?10 AND item_attr=?11 AND expires_at=?14 AND enchant_card=?15;");
                        if (!partial.IsValid)
                            return false;

                        bool shortcutStacks = PvfScriptHelpers.HasShortcutStacks(item.Space, grant.Begin, grant.Stackable);
                        partial.BindInt64(1, characterId);
                        partial.BindInt64(2, item.ItemKey);
                        partial.BindInt(3, item.Space);
                        partial.BindInt64(4, grant.StackLimit);
                        partial.BindInt64(5, grant.Begin);
                        partial.BindInt64(6, grant.End);
                        partial.BindInt64(7, item.Durability);
                        partial.BindInt64(8, item.EnhanceType);
                        partial.BindInt64(9, item.EnhanceValue);
                        partial.BindInt(10, item.Sealed ? 1 : 0);
                        partial.BindInt(11, item.ItemAttr);
                        partial.BindInt64(12, shortcutStacks ? 3u : grant.ExtraStackBegin);
                        partial.BindInt64(13, shortcutStacks ? 8u : grant.ExtraStackEnd);
                        partial.BindInt64(14, item.ExpiresAt);
                        partial.BindInt64(15, item.EnchantCard);

                        if (!partial.StepRow())
                            return false;
                        if (!partial.ColIsNull(0))
                            count = Math.Min(count, partial.ColUInt(0));
                    }

                    item.ItemCount = count;
                    StoreItemResult stored = StoreItemLocked(
                        characterId,
                        item,
                        grant.Begin,
                        grant.End,
                        grant.Stackable,
                        grant.StackLimit,
                        out uint storedSlot,
                        grant.ExtraStackBegin,
                        grant.ExtraStackEnd);
                    if (stored != StoreItemResult.Ok)
                    {
                        rewardResult = stored;
                        return false;
                    }

                    item.SlotIndex = storedSlot;
                    delivered.Add(item);
                    remaining -= count;
                }
            }

            if (!tx.Commit())
                return false;

            balance = updatedBalance;
            granted.AddRange(delivered);
            consumed.AddRange(removed);
            rewardResult = StoreItemResult.Ok;
            return true;
        }
    }
}
