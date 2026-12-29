using SQLitePCL;

namespace Citris60.Server;

public sealed partial class CharacterStore
{
    private static readonly byte[] EmptyAvatarSockets = new byte[30];

    private static ReadOnlySpan<byte> NormalizeAvatarSockets(byte[]? sockets) =>
        sockets is { Length: 30 } ? sockets : EmptyAvatarSockets;

    // ---------------- data/character_inventory.cpp ----------------

    /// <summary>
    /// 消耗已穿戴装备 1 点耐久度（对应 character_inventory.cpp WearEquipment）。
    /// </summary>
    public bool WearEquipment(long characterId, CharacterItem expected)
    {
        lock (_mutex)
        {
            if (_db is null || expected is null || expected.Space != 3 || expected.SlotIndex > 22 || expected.Durability == 0)
                return false;

            using var update = Prepare(
                "UPDATE character_items SET durability=durability-1 " +
                "WHERE character_id=?1 AND item_space=3 AND slot_index=?2 AND item_key=?3 AND durability=?4;");
            if (!update.IsValid)
                return false;

            update.BindInt64(1, characterId);
            update.BindInt64(2, expected.SlotIndex);
            update.BindInt64(3, expected.ItemKey);
            update.BindInt64(4, expected.Durability);
            return update.StepDone() && Changes() == 1;
        }
    }

    /// <summary>
    /// 清理角色主背包与穿戴栏中的死亡之塔/迷妄之塔临时专属道具（对应 character_inventory.cpp RemoveTowerItems）。
    /// </summary>
    public bool RemoveTowerItems(long characterId, List<CharacterItem> removed)
    {
        ArgumentNullException.ThrowIfNull(removed);

        lock (_mutex)
        {
            removed.Clear();
            if (_db is null || characterId <= 0)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            var changed = new List<CharacterItem>();
            {
                using var rows = Prepare(
                    "SELECT item_space,slot_index,item_key FROM character_items " +
                    "WHERE character_id=?1 AND item_space IN(0,3) AND item_key>=?2 AND item_key<?3;");
                using var erase = Prepare(
                    "DELETE FROM character_items WHERE character_id=?1 " +
                    "AND item_space IN(0,3) AND item_key>=?2 AND item_key<?3;");
                if (!rows.IsValid || !erase.IsValid)
                    return false;

                rows.BindInt64(1, characterId);
                rows.BindInt64(2, PvfScriptHelpers.TowerItemBegin);
                rows.BindInt64(3, PvfScriptHelpers.TowerItemEnd);

                erase.BindInt64(1, characterId);
                erase.BindInt64(2, PvfScriptHelpers.TowerItemBegin);
                erase.BindInt64(3, PvfScriptHelpers.TowerItemEnd);

                int status;
                while ((status = rows.Step()) == raw.SQLITE_ROW)
                {
                    changed.Add(new CharacterItem
                    {
                        Space = rows.ColByte(0),
                        SlotIndex = (uint)rows.ColInt(1),
                        ItemKey = (uint)rows.ColInt(2),
                    });
                }

                if (status != raw.SQLITE_DONE || !erase.StepDone() || Changes() != changed.Count)
                    return false;
            }

            if (!tx.Commit())
                return false;

            removed.AddRange(changed);
            return true;
        }
    }

    /// <summary>
    /// 增加角色金币，可选计入副本师徒金币贡献（对应 character_inventory.cpp AddGold）。
    /// </summary>
    public bool AddGold(long characterId, uint amount, out uint balanceOut, bool dungeonReward = false)
    {
        balanceOut = 0;
        if (characterId <= 0 || amount == 0 || amount > int.MaxValue)
            return false;

        MentorOnlineHint mentorHint = dungeonReward ? ProbeMentorOnlineUnlocked(characterId) : default;

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            uint balance;
            {
                using var update = Prepare(
                    "UPDATE characters SET gold=gold+?2,updated_at=CURRENT_TIMESTAMP " +
                    "WHERE character_id=?1 AND gold BETWEEN 0 AND ?3;");
                using var read = Prepare("SELECT gold FROM characters WHERE character_id=?1;");
                if (!update.IsValid || !read.IsValid)
                    return false;

                update.BindInt64(1, characterId);
                update.BindInt64(2, amount);
                update.BindInt64(3, int.MaxValue - (long)amount);
                if (!update.StepDone() || Changes() != 1)
                    return false;

                read.BindInt64(1, characterId);
                if (!read.StepRow())
                    return false;

                balance = read.ColUInt(0);
                read.Reset();

                if (dungeonReward && !RecordMentorContributionLocked(characterId, amount, 0, mentorHint))
                    return false;
            }

            if (!tx.Commit())
                return false;

            balanceOut = balance;
            return true;
        }
    }

    /// <summary>
    /// 拾取或发放可堆叠道具入包快捷入口（对应 character_inventory.cpp AddItem）。
    /// </summary>
    public bool AddItem(
        long characterId,
        uint itemKey,
        uint count,
        uint durability,
        uint slotBegin,
        uint slotEnd,
        uint stackLimit,
        out uint slotOut)
    {
        var item = new CharacterItem
        {
            ItemKey = itemKey,
            ItemCount = count,
            Durability = durability,
        };
        return StoreItem(characterId, item, slotBegin, slotEnd, stackable: true, stackLimit, out slotOut) == StoreItemResult.Ok;
    }

    /// <summary>
    /// 存放单件或单组物品入指定背包/仓库区间，不附带金币结算（对应 character_inventory.cpp StoreItem，balanceOut == nullptr）。
    /// </summary>
    public StoreItemResult StoreItem(
        long characterId,
        CharacterItem item,
        uint slotBegin,
        uint slotEnd,
        bool stackable,
        uint stackLimit,
        out uint slotOut,
        uint extraStackBegin = 1,
        uint extraStackEnd = 0)
    {
        lock (_mutex)
        {
            return StoreItemCoreLocked(
                characterId, item, slotBegin, slotEnd, stackable, stackLimit, out slotOut,
                extraStackBegin, extraStackEnd, 0, 0, updateGold: false, out _, uint.MaxValue, avoidSlot: -1);
        }
    }

    /// <summary>
    /// 存放单件或单组物品入指定区间并同步结算金币（对应 character_inventory.cpp StoreItem，带 balanceOut）。
    /// </summary>
    public StoreItemResult StoreItem(
        long characterId,
        CharacterItem item,
        uint slotBegin,
        uint slotEnd,
        bool stackable,
        uint stackLimit,
        out uint slotOut,
        uint extraStackBegin,
        uint extraStackEnd,
        uint goldCredit,
        uint goldCost,
        out uint balanceOut)
    {
        lock (_mutex)
        {
            return StoreItemCoreLocked(
                characterId, item, slotBegin, slotEnd, stackable, stackLimit, out slotOut,
                extraStackBegin, extraStackEnd, goldCredit, goldCost, updateGold: true, out balanceOut, uint.MaxValue, avoidSlot: -1);
        }
    }

    /// <summary>
    /// 已持锁状态下存放物品，不附带金币结算（对应 character_inventory.cpp StoreItemLocked，balanceOut == nullptr）。
    /// </summary>
    internal StoreItemResult StoreItemLocked(
        long characterId,
        CharacterItem item,
        uint slotBegin,
        uint slotEnd,
        bool stackable,
        uint stackLimit,
        out uint slotOut,
        uint extraStackBegin = 1,
        uint extraStackEnd = 0,
        uint preferredSlot = uint.MaxValue,
        int avoidSlot = -1)
    {
        return StoreItemCoreLocked(
            characterId, item, slotBegin, slotEnd, stackable, stackLimit, out slotOut,
            extraStackBegin, extraStackEnd, 0, 0, updateGold: false, out _, preferredSlot, avoidSlot);
    }

    /// <summary>
    /// 已持锁状态下存放物品并同步结算金币（对应 character_inventory.cpp StoreItemLocked，带 balanceOut）。
    /// </summary>
    internal StoreItemResult StoreItemLocked(
        long characterId,
        CharacterItem item,
        uint slotBegin,
        uint slotEnd,
        bool stackable,
        uint stackLimit,
        out uint slotOut,
        uint extraStackBegin,
        uint extraStackEnd,
        uint goldCredit,
        uint goldCost,
        out uint balanceOut,
        uint preferredSlot = uint.MaxValue,
        int avoidSlot = -1)
    {
        return StoreItemCoreLocked(
            characterId, item, slotBegin, slotEnd, stackable, stackLimit, out slotOut,
            extraStackBegin, extraStackEnd, goldCredit, goldCost, updateGold: true, out balanceOut, preferredSlot, avoidSlot);
    }

    /// <summary>
    /// 存放可堆叠或单件物品入包：若存在兼容未满旧格则先逐格补满，剩余数量再按堆叠上限拆分入新格，全过程由保存点保证原子性。
    /// </summary>
    public StoreItemResult StoreItemSplit(
        long characterId,
        CharacterItem item,
        uint slotBegin,
        uint slotEnd,
        bool stackable,
        uint stackLimit,
        List<CharacterItem> storedOut,
        uint extraStackBegin = 1,
        uint extraStackEnd = 0)
    {
        lock (_mutex)
        {
            return StoreItemSplitLocked(
                characterId,
                item,
                slotBegin,
                slotEnd,
                stackable,
                stackLimit,
                storedOut,
                extraStackBegin,
                extraStackEnd);
        }
    }

    /// <summary>
    /// 已持锁状态下原子拆分并补满未满旧格后存入目标容器。
    /// </summary>
    internal StoreItemResult StoreItemSplitLocked(
        long characterId,
        CharacterItem item,
        uint slotBegin,
        uint slotEnd,
        bool stackable,
        uint stackLimit,
        List<CharacterItem> storedOut,
        uint extraStackBegin = 1,
        uint extraStackEnd = 0,
        uint preferredSlot = uint.MaxValue,
        int avoidSlot = -1)
    {
        if (_db is null)
            return StoreItemResult.DatabaseError;
        if (item is null || storedOut is null || characterId <= 0)
            return StoreItemResult.Invalid;

        if (!stackable)
        {
            CharacterItem single = item.Clone();
            StoreItemResult singleResult = StoreItemCoreLocked(
                characterId,
                single,
                slotBegin,
                slotEnd,
                stackable: false,
                stackLimit,
                out uint singleSlot,
                extraStackBegin,
                extraStackEnd,
                0,
                0,
                updateGold: false,
                out _,
                preferredSlot,
                avoidSlot);
            if (singleResult == StoreItemResult.Ok)
            {
                single.SlotIndex = singleSlot;
                storedOut.Add(single);
            }
            return singleResult;
        }

        if (item.ItemCount == 0 || stackLimit == 0 || stackLimit > int.MaxValue)
            return StoreItemResult.Invalid;

        using var sp = Savepoint("store_item_split");
        if (!sp.Ok)
            return StoreItemResult.DatabaseError;

        CharacterItem source = item.Clone();
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        bool hasExpiryRule = _itemExpiryRules.TryGetValue(source.ItemKey, out ItemExpiryRule expiryRule);
        if (hasExpiryRule || source.ExpiresAt != 0)
        {
            uint normDur = source.Durability;
            long normExp = source.ExpiresAt;
            if (!ItemExpiryRules.NormalizeStackExpiry(hasExpiryRule ? expiryRule : default, now, ref normDur, ref normExp))
                return StoreItemResult.Invalid;
            source.Durability = normDur;
            source.ExpiresAt = normExp;
        }

        bool shortcutStacks = PvfScriptHelpers.HasShortcutStacks(source.Space, slotBegin, stackable: true);
        uint effExtraBegin = shortcutStacks ? 3u : extraStackBegin;
        uint effExtraEnd = shortcutStacks ? 8u : extraStackEnd;

        var added = new List<CharacterItem>();
        uint remaining = source.ItemCount;
        while (remaining != 0)
        {
            if (added.Count >= 254)
                return StoreItemResult.Full;

            uint chunkCount = Math.Min(remaining, stackLimit);
            using (var partial = Prepare(
                "SELECT (?4 - item_count) FROM character_items WHERE character_id=?1 " +
                "AND item_key=?2 AND item_space=?3 AND (slot_index BETWEEN ?5 AND ?6 OR slot_index BETWEEN ?12 AND ?13) " +
                "AND item_count>0 AND item_count<?4 AND durability=?7 AND enhance_type=?8 AND enhance_value=?9 " +
                "AND sealed=?10 AND item_attr=?11 AND expires_at=?14 AND enchant_card=?15 " +
                "AND (?16<0 OR item_space<>0 OR slot_index<>?16) " +
                "ORDER BY slot_index LIMIT 1;"))
            {
                if (!partial.IsValid)
                    return StoreItemResult.DatabaseError;

                partial.BindInt64(1, characterId);
                partial.BindInt64(2, source.ItemKey);
                partial.BindInt(3, source.Space);
                partial.BindInt64(4, stackLimit);
                partial.BindInt64(5, slotBegin);
                partial.BindInt64(6, slotEnd);
                partial.BindInt64(7, source.Durability);
                partial.BindInt64(8, source.EnhanceType);
                partial.BindInt64(9, source.EnhanceValue);
                partial.BindInt(10, source.Sealed ? 1 : 0);
                partial.BindInt(11, source.ItemAttr);
                partial.BindInt64(12, effExtraBegin);
                partial.BindInt64(13, effExtraEnd);
                partial.BindInt64(14, source.ExpiresAt);
                partial.BindInt64(15, source.EnchantCard);
                partial.BindInt(16, avoidSlot);

                int partialStatus = partial.Step();
                if (partialStatus == raw.SQLITE_ROW)
                    chunkCount = Math.Min(chunkCount, partial.ColUInt(0));
                else if (partialStatus != raw.SQLITE_DONE)
                    return StoreItemResult.DatabaseError;
            }

            CharacterItem chunk = source.Clone();
            chunk.ItemCount = chunkCount;
            StoreItemResult chunkResult = StoreItemCoreLocked(
                characterId,
                chunk,
                slotBegin,
                slotEnd,
                stackable: true,
                stackLimit,
                out uint storedSlot,
                extraStackBegin,
                extraStackEnd,
                0,
                0,
                updateGold: false,
                out _,
                preferredSlot,
                avoidSlot);
            if (chunkResult != StoreItemResult.Ok)
                return chunkResult;

            chunk.SlotIndex = storedSlot;
            added.Add(chunk);
            remaining -= chunkCount;
        }

        if (!sp.Release())
            return StoreItemResult.DatabaseError;

        storedOut.AddRange(added);
        return StoreItemResult.Ok;
    }

    private StoreItemResult StoreItemCoreLocked(
        long characterId,
        CharacterItem item,
        uint slotBegin,
        uint slotEnd,
        bool stackable,
        uint stackLimit,
        out uint slotOut,
        uint extraStackBegin,
        uint extraStackEnd,
        uint goldCredit,
        uint goldCost,
        bool updateGold,
        out uint balanceOut,
        uint preferredSlot,
        int avoidSlot)
    {
        slotOut = 0;
        balanceOut = 0;
        if (_db is null)
            return StoreItemResult.DatabaseError;
        if (item is null)
            return StoreItemResult.Invalid;

        if (PvfScriptHelpers.HasShortcutStacks(item.Space, slotBegin, stackable))
        {
            extraStackBegin = 3;
            extraStackEnd = 8;
        }

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        bool hasExpiryRule = _itemExpiryRules.TryGetValue(item.ItemKey, out ItemExpiryRule expiryRule);
        bool timedStack = stackable && (hasExpiryRule || item.ExpiresAt != 0);
        if (timedStack)
        {
            uint normDurability = item.Durability;
            long normExpires = item.ExpiresAt;
            if (!ItemExpiryRules.NormalizeStackExpiry(hasExpiryRule ? expiryRule : default, now, ref normDurability, ref normExpires))
                return StoreItemResult.Invalid;
            item.Durability = normDurability;
            item.ExpiresAt = normExpires;
        }

        uint itemKey = item.ItemKey;
        uint count = item.ItemCount;
        uint durability = item.Durability;

        if (characterId <= 0 ||
            (itemKey == 0 && !updateGold) ||
            slotEnd < slotBegin ||
            slotEnd > ushort.MaxValue ||
            item.Space is not (0 or 1 or 2 or 3 or 7) ||
            durability > ushort.MaxValue ||
            item.EnhanceType > byte.MaxValue ||
            item.ExpiresAt < 0 ||
            (item.ExpiresAt != 0 && item.ExpiresAt <= now) ||
            item.QualitySeed < -1 ||
            item.QualitySeed > int.MaxValue ||
            (stackable && (count == 0 || count > stackLimit || item.QualitySeed != -1)))
        {
            return StoreItemResult.Invalid;
        }

        if (item.Space == 2)
        {
            using var capacity = Prepare("SELECT cargo_capacity FROM characters WHERE character_id=?1;");
            if (!capacity.IsValid)
                return StoreItemResult.DatabaseError;
            capacity.BindInt64(1, characterId);
            if (!capacity.StepRow() ||
                slotEnd >= (uint)capacity.ColInt(0) ||
                extraStackBegin <= extraStackEnd)
            {
                return StoreItemResult.Invalid;
            }
        }

        using var sp = Savepoint("store_item");
        if (!sp.Ok)
            return StoreItemResult.DatabaseError;

        uint balance = 0;
        if (updateGold)
        {
            using var updateGoldStmt = Prepare(
                "UPDATE characters SET gold=gold+?2-?3,updated_at=CURRENT_TIMESTAMP " +
                "WHERE character_id=?1 AND gold>=?3 AND gold+?2-?3 BETWEEN 0 AND 2147483647;");
            using var readGoldStmt = Prepare("SELECT gold FROM characters WHERE character_id=?1;");
            if (!updateGoldStmt.IsValid || !readGoldStmt.IsValid)
                return StoreItemResult.DatabaseError;

            updateGoldStmt.BindInt64(1, characterId);
            updateGoldStmt.BindInt64(2, goldCredit);
            updateGoldStmt.BindInt64(3, goldCost);
            if (!updateGoldStmt.StepDone() || Changes() != 1)
                return StoreItemResult.Invalid;

            readGoldStmt.BindInt64(1, characterId);
            if (!readGoldStmt.StepRow())
                return StoreItemResult.DatabaseError;

            balance = readGoldStmt.ColUInt(0);
            readGoldStmt.Reset();
            updateGoldStmt.Dispose();
            readGoldStmt.Dispose();

            if (itemKey == 0)
            {
                if (!sp.Release())
                    return StoreItemResult.DatabaseError;
                balanceOut = balance;
                return StoreItemResult.Ok;
            }
        }

        {
            using var existing = Prepare(
                "SELECT slot_index FROM character_items WHERE character_id=?1 AND item_key=?2 " +
                "AND durability=?3 AND enhance_type=?8 AND enhance_value=?9 AND item_space=?7 AND sealed=?12 AND item_attr=?13 " +
                "AND (slot_index BETWEEN ?4 AND ?5 OR slot_index BETWEEN ?10 AND ?11) " +
                "AND item_count>0 AND item_count<=?6 AND expires_at=?14 AND enchant_card=?15 " +
                "AND (?16<0 OR item_space<>0 OR slot_index<>?16) " +
                "ORDER BY slot_index LIMIT 1;");
            if (!existing.IsValid)
                return StoreItemResult.DatabaseError;

            existing.BindInt64(1, characterId);
            existing.BindInt64(2, itemKey);
            existing.BindInt64(3, durability);
            existing.BindInt64(4, slotBegin);
            existing.BindInt64(5, slotEnd);
            existing.BindInt64(6, stackable ? stackLimit - count : 0u);
            existing.BindInt(7, item.Space);
            existing.BindInt64(8, item.EnhanceType);
            existing.BindInt64(9, item.EnhanceValue);
            existing.BindInt64(10, extraStackBegin);
            existing.BindInt64(11, extraStackEnd);
            existing.BindInt(12, item.Sealed ? 1 : 0);
            existing.BindInt(13, item.ItemAttr);
            existing.BindInt64(14, item.ExpiresAt);
            existing.BindInt64(15, item.EnchantCard);
            existing.BindInt(16, avoidSlot);

            int existingResult = existing.Step();
            if (existingResult == raw.SQLITE_ROW)
            {
                uint mergedSlot = existing.ColUInt(0);
                existing.Reset();
                existing.Dispose();

                using (var merge = Prepare(
                    "UPDATE character_items SET item_count=item_count+?3 " +
                    "WHERE character_id=?1 AND slot_index=?2 AND item_count<=?4 AND item_space=?5;"))
                {
                    if (!merge.IsValid)
                        return StoreItemResult.DatabaseError;

                    merge.BindInt64(1, characterId);
                    merge.BindInt64(2, mergedSlot);
                    merge.BindInt64(3, count);
                    merge.BindInt64(4, stackLimit - count);
                    merge.BindInt(5, item.Space);
                    if (!merge.StepDone() || Changes() != 1)
                        return StoreItemResult.DatabaseError;
                }

                if (!sp.Release())
                    return StoreItemResult.DatabaseError;

                if (updateGold)
                    balanceOut = balance;
                slotOut = mergedSlot;
                return StoreItemResult.Ok;
            }

            if (existingResult != raw.SQLITE_DONE)
                return StoreItemResult.DatabaseError;
        }

        uint slot = uint.MaxValue;
        {
            using var occupied = Prepare(
                "SELECT 1 FROM character_items WHERE character_id=?1 AND slot_index=?2 AND item_space=?3;");
            if (!occupied.IsValid)
                return StoreItemResult.DatabaseError;

            var candidates = new List<uint>();
            if (preferredSlot >= slotBegin && preferredSlot <= slotEnd)
                candidates.Add(preferredSlot);

            if (stackable && item.Space == 0 && slotBegin == 41 && slotEnd == 72 &&
                extraStackBegin == 3 && extraStackEnd == 8)
            {
                for (uint candidate = 3; candidate <= 8; candidate++)
                    candidates.Add(candidate);
            }

            for (uint candidate = slotBegin; candidate <= slotEnd; candidate++)
                candidates.Add(candidate);

            foreach (uint candidate in candidates)
            {
                if (avoidSlot >= 0 && item.Space == 0 && candidate == (uint)avoidSlot)
                    continue;

                occupied.Reset();
                occupied.BindInt64(1, characterId);
                occupied.BindInt(2, (int)candidate);
                occupied.BindInt(3, item.Space);
                int result = occupied.Step();
                if (result == raw.SQLITE_DONE)
                {
                    slot = candidate;
                    break;
                }
                if (result != raw.SQLITE_ROW)
                    return StoreItemResult.DatabaseError;
            }
        }

        if (slot == uint.MaxValue)
            return StoreItemResult.Full;

        using (var insert = Prepare(
            "INSERT INTO character_items(character_id,slot_index,item_key,item_count,durability,item_space,enhance_type,enhance_value,sealed,item_attr,expires_at,enchant_card,quality_seed,avatar_sockets) " +
            "VALUES(?1,?2,?3,?4,?5,?6,?7,?8,?9,?10,?11,?12,?13,?14);"))
        {
            if (!insert.IsValid)
                return StoreItemResult.DatabaseError;

            insert.BindInt64(1, characterId);
            insert.BindInt(2, (int)slot);
            insert.BindInt64(3, itemKey);
            insert.BindInt64(4, count);
            insert.BindInt(5, (int)durability);
            insert.BindInt(6, item.Space);
            insert.BindInt64(7, item.EnhanceType);
            insert.BindInt64(8, item.EnhanceValue);
            insert.BindInt(9, item.Sealed ? 1 : 0);
            insert.BindInt(10, item.ItemAttr);
            insert.BindInt64(11, item.ExpiresAt);
            insert.BindInt64(12, item.EnchantCard);
            insert.BindInt64(13, item.QualitySeed);
            insert.BindBlob(14, NormalizeAvatarSockets(item.AvatarSockets));

            if (!insert.StepDone())
                return StoreItemResult.DatabaseError;
        }

        if (!sp.Release())
            return StoreItemResult.DatabaseError;

        if (updateGold)
            balanceOut = balance;
        slotOut = slot;
        return StoreItemResult.Ok;
    }

    /// <summary>
    /// 背包/装扮栏/宠物栏与穿戴栏交换或穿脱装备（对应 character_inventory.cpp SwapEquipment）。
    /// </summary>
    public bool SwapEquipment(
        long characterId,
        byte bagSpace,
        ushort bagSlot,
        ushort equipmentSlot,
        uint expectedBagItem,
        uint expectedEquipmentItem,
        ushort requiredLevel = 0,
        ushort allowance = 0,
        bool incomingClearAvatar = false,
        bool outgoingClearAvatar = false,
        byte requiredCreatureLevel = 0)
    {
        lock (_mutex)
        {
            bool validSlots =
                (bagSpace == 0 && bagSlot is >= 3 and <= 40 && equipmentSlot is >= 9 and <= 18) ||
                (bagSpace == 1 && bagSlot <= 104 && equipmentSlot <= 8) ||
                (bagSpace == 7 && ((bagSlot < 140 && equipmentSlot == 19) ||
                                  (bagSlot is >= 140 and <= 188 && equipmentSlot is >= 20 and <= 22)));

            if (_db is null || characterId <= 0 || !validSlots || (expectedBagItem == 0 && expectedEquipmentItem == 0))
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            if (expectedBagItem != 0 && bagSpace == 7 && equipmentSlot is >= 20 and <= 22)
            {
                // 穿戴或替换宠物装备时，必须在事务内校验当前槽位 19 已穿戴未过期宠物且宠物等级达标
                using var petCheck = Prepare(
                    "SELECT p.level FROM character_items i JOIN character_creatures p " +
                    "ON p.character_id=i.character_id AND p.creature_uid=i.creature_uid " +
                    "WHERE i.character_id=?1 AND i.item_space=3 AND i.slot_index=19 AND i.creature_uid<>0 " +
                    "AND (i.expires_at=0 OR i.expires_at>?2);");
                if (!petCheck.IsValid)
                    return false;
                petCheck.BindInt64(1, characterId);
                petCheck.BindInt64(2, now);
                if (!petCheck.StepRow() || petCheck.ColInt(0) < requiredCreatureLevel)
                    return false;
            }

            if (expectedBagItem != 0 && requiredLevel != 0)
            {
                using var eligibility = Prepare(
                    "SELECT c.level,COALESCE((SELECT MAX(p.expires_at) FROM account_premiums p " +
                    "WHERE p.account_id=c.account_id AND p.service_id IN (9,10,11,22)),0) FROM characters c WHERE c.character_id=?1;");
                if (!eligibility.IsValid)
                    return false;
                eligibility.BindInt64(1, characterId);
                if (!eligibility.StepRow())
                    return false;

                int level = eligibility.ColInt(0);
                if (level < requiredLevel &&
                    (allowance == 0 || level + allowance < requiredLevel || eligibility.ColInt64(1) <= now))
                {
                    return false;
                }
            }

            using (var check = Prepare(
                "SELECT item_key,item_count,expires_at FROM character_items " +
                "WHERE character_id=?1 AND item_space=?2 AND slot_index=?3;"))
            {
                if (!check.IsValid)
                    return false;

                for (int side = 0; side < 2; side++)
                {
                    check.Reset();
                    check.BindInt64(1, characterId);
                    check.BindInt(2, side != 0 ? 3 : bagSpace);
                    check.BindInt(3, side != 0 ? equipmentSlot : bagSlot);
                    uint expected = side != 0 ? expectedEquipmentItem : expectedBagItem;
                    int result = check.Step();

                    if (expected != 0)
                    {
                        if (result != raw.SQLITE_ROW ||
                            check.ColInt64(0) != expected ||
                            check.ColInt64(1) <= 0 ||
                            (check.ColInt64(2) != 0 && check.ColInt64(2) <= now))
                        {
                            return false;
                        }
                    }
                    else if (result != raw.SQLITE_DONE)
                    {
                        return false;
                    }
                }
            }

            if (bagSpace == 1)
            {
                uint appearance = incomingClearAvatar && expectedEquipmentItem != 0 && !outgoingClearAvatar
                    ? expectedEquipmentItem
                    : 0u;
                using var save = Prepare(
                    "INSERT INTO character_avatar_looks(character_id,slot,item_key) VALUES(?1,?2,?3) " +
                    "ON CONFLICT(character_id,slot) DO UPDATE SET item_key=excluded.item_key;");
                if (!save.IsValid)
                    return false;
                save.BindInt64(1, characterId);
                save.BindInt(2, equipmentSlot);
                save.BindInt64(3, appearance);
                if (!save.StepDone())
                    return false;
            }

            using (var move = Prepare(
                "UPDATE character_items SET item_space=?4,slot_index=?5 " +
                "WHERE character_id=?1 AND item_space=?2 AND slot_index=?3;"))
            {
                if (!move.IsValid)
                    return false;

                bool Relocate(int fromSpace, int fromSlot, int toSpace, int toSlot)
                {
                    move.Reset();
                    move.BindInt64(1, characterId);
                    move.BindInt(2, fromSpace);
                    move.BindInt(3, fromSlot);
                    move.BindInt(4, toSpace);
                    move.BindInt(5, toSlot);
                    return move.StepDone() && Changes() == 1;
                }

                if (expectedBagItem != 0 && !Relocate(bagSpace, bagSlot, bagSpace, -1))
                    return false;
                if (expectedEquipmentItem != 0 && !Relocate(3, equipmentSlot, bagSpace, bagSlot))
                    return false;
                if (expectedBagItem != 0 && !Relocate(bagSpace, -1, 3, equipmentSlot))
                    return false;
            }

            if (expectedBagItem != 0 && (bagSpace == 0 || bagSpace == 7))
            {
                using var unseal = Prepare(
                    "UPDATE character_items SET sealed=0 WHERE character_id=?1 AND item_space=3 AND slot_index=?2;");
                if (!unseal.IsValid)
                    return false;
                unseal.BindInt64(1, characterId);
                unseal.BindInt(2, equipmentSlot);
                if (!unseal.StepDone() || Changes() != 1)
                    return false;
            }

            return tx.Commit();
        }
    }

    /// <summary>
    /// s233 降级联动：把穿戴栏（item_space=3）里不再满足等级要求的物品按请求顺序移动到目标容器（0 物品栏 / 1 装扮栏 / 7 宠物栏）的第一个空槽。
    /// 目标容器在 [SlotBegin..SlotEnd] 内已满时跳过该件（保持穿戴，skipped++）；装扮卸下时同时清 character_avatar_looks 对应槽。
    /// 整批单事务：任一数据库步骤失败整体回滚并返回 false。UPDATE 会触发 move_item_lock 自动迁移装备锁。
    /// </summary>
    public bool UnequipGearToBag(
        long accountId,
        long characterId,
        IReadOnlyList<UnequipGearRequest> requests,
        List<UnequipGearMove> moved,
        out int skipped)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(moved);
        moved.Clear();
        skipped = 0;

        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || requests.Count == 0)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            using (var owner = Prepare("SELECT 1 FROM characters WHERE character_id=?1 AND account_id=?2;"))
            {
                if (!owner.IsValid)
                    return false;
                owner.BindInt64(1, characterId);
                owner.BindInt64(2, accountId);
                if (!owner.StepRow())
                    return false;
            }

            var occupied = new Dictionary<byte, HashSet<int>>();
            using (var scan = Prepare("SELECT item_space,slot_index FROM character_items WHERE character_id=?1;"))
            {
                if (!scan.IsValid)
                    return false;
                scan.BindInt64(1, characterId);
                int status;
                while ((status = scan.Step()) == raw.SQLITE_ROW)
                {
                    byte sp = scan.ColByte(0);
                    int sl = scan.ColInt(1);
                    if (sl < 0)
                        continue;
                    if (!occupied.TryGetValue(sp, out HashSet<int>? set))
                    {
                        set = new HashSet<int>();
                        occupied[sp] = set;
                    }
                    set.Add(sl);
                }
                if (status != raw.SQLITE_DONE)
                    return false;
            }

            using var relocate = Prepare(
                "UPDATE character_items SET item_space=?1,slot_index=?2 " +
                "WHERE character_id=?3 AND item_space=3 AND slot_index=?4 AND item_key=?5;");
            using var clearLook = Prepare(
                "DELETE FROM character_avatar_looks WHERE character_id=?1 AND slot=?2;");
            if (!relocate.IsValid || !clearLook.IsValid)
                return false;

            var done = new List<UnequipGearMove>(requests.Count);
            foreach (UnequipGearRequest req in requests)
            {
                if (req.ItemKey == 0 || req.TargetSpace is not (0 or 1 or 7) || req.SlotBegin > req.SlotEnd)
                    return false;

                if (!occupied.TryGetValue(req.TargetSpace, out HashSet<int>? set))
                {
                    set = new HashSet<int>();
                    occupied[req.TargetSpace] = set;
                }

                int target = -1;
                for (int slot = req.SlotBegin; slot <= req.SlotEnd; slot++)
                {
                    if (!set.Contains(slot))
                    {
                        target = slot;
                        break;
                    }
                }
                if (target < 0)
                {
                    skipped++;
                    continue;
                }

                relocate.Reset();
                relocate.BindInt(1, req.TargetSpace);
                relocate.BindInt(2, target);
                relocate.BindInt64(3, characterId);
                relocate.BindInt(4, req.EquipSlot);
                relocate.BindInt64(5, req.ItemKey);
                if (!relocate.StepDone() || Changes() != 1)
                {
                    skipped++;
                    continue;
                }
                set.Add(target);

                if (req.TargetSpace == 1)
                {
                    clearLook.Reset();
                    clearLook.BindInt64(1, characterId);
                    clearLook.BindInt(2, req.EquipSlot);
                    if (!clearLook.StepDone())
                        return false;
                }

                done.Add(new UnequipGearMove
                {
                    FromSlot = req.EquipSlot,
                    ItemKey = req.ItemKey,
                    ToSpace = req.TargetSpace,
                    ToSlot = (ushort)target,
                });
            }

            if (!tx.Commit())
                return false;

            moved.AddRange(done);
            return true;
        }
    }

    /// <summary>
    /// 同一空间内两槽位交换或同类堆叠合并（对应 character_inventory.cpp SwapBagItems，无 movedCount 输出）。
    /// </summary>
    public bool SwapBagItems(
        long characterId,
        byte space,
        ushort firstSlot,
        ushort secondSlot,
        uint firstItem,
        uint secondItem,
        uint firstCount,
        uint stackLimit = 1)
        => SwapBagItems(characterId, space, firstSlot, secondSlot, firstItem, secondItem, firstCount, stackLimit, out _);

    /// <summary>
    /// 同一空间内两槽位交换或同类堆叠合并，输出实际合并数量（对应 character_inventory.cpp SwapBagItems）。
    /// </summary>
    public bool SwapBagItems(
        long characterId,
        byte space,
        ushort firstSlot,
        ushort secondSlot,
        uint firstItem,
        uint secondItem,
        uint firstCount,
        uint stackLimit,
        out uint movedCount)
    {
        movedCount = 0;

        lock (_mutex)
        {
            static int PetBand(ushort s) => s < 140 ? 0 : s < 189 ? 1 : 2;

            bool validSlots =
                (space == 0 && firstSlot is >= 3 and <= 231 && secondSlot is >= 3 and <= 231) ||
                (space == 2 && firstSlot < 120 && secondSlot < 120) ||
                (space == 1 && firstSlot <= 104 && secondSlot <= 104) ||
                (space == 7 && firstSlot <= 237 && secondSlot <= 237 && PetBand(firstSlot) == PetBand(secondSlot));

            if (_db is null || characterId <= 0 || !validSlots || firstSlot == secondSlot || (firstItem == 0 && secondItem == 0))
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            if (space == 2)
            {
                using var capacity = Prepare("SELECT cargo_capacity FROM characters WHERE character_id=?1;");
                if (!capacity.IsValid)
                    return false;
                capacity.BindInt64(1, characterId);
                if (!capacity.StepRow())
                    return false;
                int cap = capacity.ColInt(0);
                if (firstSlot >= cap || secondSlot >= cap)
                    return false;
            }

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using (var check = Prepare(
                "SELECT item_key,item_count,expires_at FROM character_items " +
                "WHERE character_id=?1 AND item_space=?2 AND slot_index=?3;"))
            {
                if (!check.IsValid)
                    return false;

                for (int side = 0; side < 2; side++)
                {
                    check.Reset();
                    check.BindInt64(1, characterId);
                    check.BindInt(2, space);
                    check.BindInt(3, side != 0 ? secondSlot : firstSlot);
                    uint expected = side != 0 ? secondItem : firstItem;
                    int result = check.Step();

                    if (result == raw.SQLITE_ROW && check.ColInt64(2) != 0 && check.ColInt64(2) <= now)
                        return false;

                    if (expected != 0)
                    {
                        if (result != raw.SQLITE_ROW || check.ColInt64(0) != expected)
                            return false;

                        if (side == 0 && firstCount != 0)
                        {
                            long currentCount = check.ColInt64(1);
                            if (stackLimit > 1 && firstItem == secondItem
                                ? currentCount < firstCount
                                : currentCount != firstCount)
                            {
                                return false;
                            }
                        }
                    }
                    else if (result != raw.SQLITE_DONE || (side == 0 && firstCount != 0))
                    {
                        return false;
                    }
                }
            }

            if (stackLimit > 1 && firstItem != 0 && firstItem == secondItem)
            {
                uint amount;
                using (var compatible = Prepare(
                    "SELECT a.item_count,b.item_count FROM character_items a JOIN character_items b " +
                    "ON a.character_id=b.character_id AND a.item_space=b.item_space AND a.item_key=b.item_key " +
                    "AND a.durability=b.durability AND a.enhance_type=b.enhance_type AND a.enhance_value=b.enhance_value " +
                    "AND a.sealed=b.sealed AND a.item_attr=b.item_attr AND a.expires_at=b.expires_at " +
                    "AND a.enchant_card=b.enchant_card AND a.creature_uid=0 AND b.creature_uid=0 " +
                    "AND a.quality_seed=-1 AND b.quality_seed=-1 " +
                    "WHERE a.character_id=?1 AND a.item_space=?2 AND a.slot_index=?3 AND b.slot_index=?4;"))
                {
                    if (!compatible.IsValid)
                        return false;

                    compatible.BindInt64(1, characterId);
                    compatible.BindInt(2, space);
                    compatible.BindInt(3, firstSlot);
                    compatible.BindInt(4, secondSlot);

                    // 同 ID 但过期时间/属性不兼容的堆叠严禁在客户端合并
                    if (!compatible.StepRow())
                        return false;

                    uint source = compatible.ColUInt(0);
                    uint target = compatible.ColUInt(1);
                    if (source == 0 || firstCount == 0 || target >= stackLimit)
                        return false;

                    amount = Math.Min(firstCount, stackLimit - target);
                }

                using (var merge = Prepare(
                    "UPDATE character_items SET item_count=item_count+CASE WHEN slot_index=?3 THEN -?5 ELSE ?5 END " +
                    "WHERE character_id=?1 AND item_space=?2 AND slot_index IN(?3,?4);"))
                {
                    if (!merge.IsValid)
                        return false;
                    merge.BindInt64(1, characterId);
                    merge.BindInt(2, space);
                    merge.BindInt(3, firstSlot);
                    merge.BindInt(4, secondSlot);
                    merge.BindInt64(5, amount);
                    if (!merge.StepDone() || Changes() != 2)
                        return false;
                }

                using (var erase = Prepare(
                    "DELETE FROM character_items WHERE character_id=?1 AND item_space=?2 AND slot_index=?3 AND item_count=0;"))
                {
                    if (!erase.IsValid)
                        return false;
                    erase.BindInt64(1, characterId);
                    erase.BindInt(2, space);
                    erase.BindInt(3, firstSlot);
                    if (!erase.StepDone())
                        return false;
                }

                if (!tx.Commit())
                    return false;

                movedCount = amount;
                return true;
            }

            using (var move = Prepare(
                "UPDATE character_items SET slot_index=?4 " +
                "WHERE character_id=?1 AND item_space=?2 AND slot_index=?3;"))
            {
                if (!move.IsValid)
                    return false;

                bool Relocate(int from, int to)
                {
                    move.Reset();
                    move.BindInt64(1, characterId);
                    move.BindInt(2, space);
                    move.BindInt(3, from);
                    move.BindInt(4, to);
                    return move.StepDone() && Changes() == 1;
                }

                if (firstItem != 0 && !Relocate(firstSlot, -1))
                    return false;
                if (secondItem != 0 && !Relocate(secondSlot, firstSlot))
                    return false;
                if (firstItem != 0 && !Relocate(-1, secondSlot))
                    return false;
            }

            return tx.Commit();
        }
    }

    /// <summary>
    /// 已持锁状态下扣减主背包指定堆叠格 1 个道具（对应 character_inventory.cpp ConsumeStackLocked）。
    /// </summary>
    internal bool ConsumeStackLocked(long characterId, ushort slot, uint item, uint expectedCount)
    {
        using var consume = Prepare(expectedCount == 1
            ? "DELETE FROM character_items WHERE character_id=?1 AND item_space=0 AND slot_index=?2 AND item_key=?3 AND item_count=?4;"
            : "UPDATE character_items SET item_count=item_count-1 WHERE character_id=?1 AND item_space=0 AND slot_index=?2 AND item_key=?3 AND item_count=?4;");
        if (!consume.IsValid)
            return false;

        consume.BindInt64(1, characterId);
        consume.BindInt(2, slot);
        consume.BindInt64(3, item);
        consume.BindInt64(4, expectedCount);
        return consume.StepDone() && Changes() == 1;
    }

    /// <summary>
    /// 消耗快捷栏或消耗品栏 1 个堆叠道具（对应 character_inventory.cpp ConsumeStack）。
    /// </summary>
    public bool ConsumeStack(long characterId, ushort slot, uint item, uint expectedCount)
    {
        lock (_mutex)
        {
            if (_db is null || characterId <= 0 || item == 0 || expectedCount == 0 ||
                !(slot is (>= 3 and <= 8) or (>= 41 and <= 72)))
            {
                return false;
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            if (!ConsumeStackLocked(characterId, slot, item, expectedCount))
                return false;

            return tx.Commit();
        }
    }

    /// <summary>
    /// 整理紧缩主背包五分区或个人仓库槽位，并在提供堆叠上限解析器时自动合并兼容的可堆叠道具（对应 character_inventory.cpp CompactMainBag）。
    /// </summary>
    public bool CompactMainBag(long characterId, byte space = 0, Func<uint, uint>? resolveStackLimit = null)
    {
        lock (_mutex)
        {
            if (_db is null || characterId <= 0 || (space != 0 && space != 2))
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            if (resolveStackLimit is not null)
            {
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var lockedSlots = new HashSet<int>();
                using (var lockStmt = Prepare(
                    "SELECT slot_index FROM character_item_locks WHERE character_id=?1 AND item_space=?2 AND (unlock_at=0 OR unlock_at>?3);"))
                {
                    if (!lockStmt.IsValid)
                        return false;
                    lockStmt.BindInt64(1, characterId);
                    lockStmt.BindInt(2, space);
                    lockStmt.BindInt64(3, now);

                    int lockStatus;
                    while ((lockStatus = lockStmt.Step()) == raw.SQLITE_ROW)
                        lockedSlots.Add(lockStmt.ColInt(0));
                    if (lockStatus != raw.SQLITE_DONE)
                        return false;
                }

                var candidates = new List<(
                    int Slot,
                    uint ItemKey,
                    uint Count,
                    uint OriginalCount,
                    uint Limit,
                    uint Durability,
                    uint EnhanceType,
                    uint EnhanceValue,
                    bool Sealed,
                    uint ItemAttr,
                    long ExpiresAt,
                    uint EnchantCard)>();

                using (var scan = Prepare(
                    "SELECT slot_index,item_key,item_count,durability,enhance_type,enhance_value," +
                    "sealed,item_attr,expires_at,enchant_card,creature_uid,quality_seed FROM character_items " +
                    "WHERE character_id=?1 AND item_space=?2 AND ((?2=0 AND slot_index BETWEEN 9 AND 168) OR " +
                    "(?2=2 AND slot_index>=0 AND slot_index<(SELECT cargo_capacity FROM characters WHERE character_id=?1))) ORDER BY slot_index;"))
                {
                    if (!scan.IsValid)
                        return false;
                    scan.BindInt64(1, characterId);
                    scan.BindInt(2, space);

                    int scanStatus;
                    while ((scanStatus = scan.Step()) == raw.SQLITE_ROW)
                    {
                        int slotIndex = scan.ColInt(0);
                        uint itemKey = scan.ColUInt(1);
                        long rawCount = scan.ColInt64(2);
                        long expiresAt = scan.ColInt64(8);
                        long creatureUid = scan.ColInt64(10);
                        int qualitySeed = scan.ColInt(11);

                        if (lockedSlots.Contains(slotIndex) ||
                            creatureUid != 0 ||
                            qualitySeed != -1 ||
                            rawCount <= 0 ||
                            rawCount > int.MaxValue ||
                            (expiresAt != 0 && expiresAt <= now))
                        {
                            continue;
                        }

                        uint limit = resolveStackLimit(itemKey);
                        if (limit <= 1)
                            continue;

                        uint count = (uint)rawCount;
                        candidates.Add((
                            slotIndex,
                            itemKey,
                            count,
                            count,
                            limit,
                            scan.ColUInt(3),
                            scan.ColUInt(4),
                            scan.ColUInt(5),
                            scan.ColInt(6) != 0,
                            scan.ColUInt(7),
                            expiresAt,
                            scan.ColUInt(9)));
                    }

                    if (scanStatus != raw.SQLITE_DONE)
                        return false;
                }

                for (int i = 0; i < candidates.Count; i++)
                {
                    var dst = candidates[i];
                    if (dst.Count == 0 || dst.Count >= dst.Limit)
                        continue;

                    int dstTab = space == 2 ? 0 : (dst.Slot - 9) / 32;
                    for (int j = i + 1; j < candidates.Count && dst.Count < dst.Limit; j++)
                    {
                        var src = candidates[j];
                        if (src.Count == 0)
                            continue;

                        int srcTab = space == 2 ? 0 : (src.Slot - 9) / 32;
                        if (srcTab != dstTab ||
                            src.ItemKey != dst.ItemKey ||
                            src.Durability != dst.Durability ||
                            src.EnhanceType != dst.EnhanceType ||
                            src.EnhanceValue != dst.EnhanceValue ||
                            src.Sealed != dst.Sealed ||
                            src.ItemAttr != dst.ItemAttr ||
                            src.ExpiresAt != dst.ExpiresAt ||
                            src.EnchantCard != dst.EnchantCard)
                        {
                            continue;
                        }

                        uint transfer = Math.Min(dst.Limit - dst.Count, src.Count);
                        dst.Count += transfer;
                        src.Count -= transfer;
                        candidates[j] = src;
                    }
                    candidates[i] = dst;
                }

                using var updateCount = Prepare(
                    "UPDATE character_items SET item_count=?1 WHERE character_id=?2 AND item_space=?3 AND slot_index=?4;");
                using var deleteEmpty = Prepare(
                    "DELETE FROM character_items WHERE character_id=?1 AND item_space=?2 AND slot_index=?3;");
                if (!updateCount.IsValid || !deleteEmpty.IsValid)
                    return false;

                for (int i = 0; i < candidates.Count; i++)
                {
                    var row = candidates[i];
                    if (row.Count == row.OriginalCount)
                        continue;

                    if (row.Count == 0)
                    {
                        deleteEmpty.Reset();
                        deleteEmpty.BindInt64(1, characterId);
                        deleteEmpty.BindInt(2, space);
                        deleteEmpty.BindInt(3, row.Slot);
                        if (!deleteEmpty.StepDone() || Changes() != 1)
                            return false;
                    }
                    else
                    {
                        updateCount.Reset();
                        updateCount.BindInt64(1, row.Count);
                        updateCount.BindInt64(2, characterId);
                        updateCount.BindInt(3, space);
                        updateCount.BindInt(4, row.Slot);
                        if (!updateCount.StepDone() || Changes() != 1)
                            return false;
                    }
                }
            }

            var moves = new List<(int OldSlot, int NewSlot)>();
            {
                using var query = Prepare(
                    "SELECT slot_index FROM character_items WHERE character_id=?1 " +
                    "AND item_space=?2 AND ((?2=0 AND slot_index BETWEEN 9 AND 168) OR " +
                    "(?2=2 AND slot_index>=0 AND slot_index<(SELECT cargo_capacity FROM characters WHERE character_id=?1))) ORDER BY slot_index;");
                if (!query.IsValid)
                    return false;

                query.BindInt64(1, characterId);
                query.BindInt(2, space);

                int cargoNext = 0;
                Span<int> next = [9, 41, 73, 105, 137];
                int status;
                while ((status = query.Step()) == raw.SQLITE_ROW)
                {
                    int oldSlot = query.ColInt(0);
                    int newSlot = space == 2 ? cargoNext++ : next[(oldSlot - 9) / 32]++;
                    if (oldSlot != newSlot)
                        moves.Add((oldSlot, newSlot));
                }

                if (status != raw.SQLITE_DONE)
                    return false;
            }

            using (var move = Prepare(
                "UPDATE character_items SET slot_index=?1 " +
                "WHERE character_id=?2 AND item_space=?4 AND slot_index=?3;"))
            {
                if (!move.IsValid)
                    return false;

                foreach (var (oldSlot, newSlot) in moves)
                {
                    move.Reset();
                    move.BindInt(1, newSlot);
                    move.BindInt64(2, characterId);
                    move.BindInt(3, oldSlot);
                    move.BindInt(4, space);
                    if (!move.StepDone() || Changes() != 1)
                        return false;
                }
            }

            return tx.Commit();
        }
    }

    /// <summary>
    /// 批量重定位修正槽位，采用两阶段负槽位过渡避免唯一键冲突（对应 character_inventory.cpp RelocateItems）。
    /// </summary>
    public bool RelocateItems(long characterId, IReadOnlyList<ItemPlacement> moves)
    {
        ArgumentNullException.ThrowIfNull(moves);

        lock (_mutex)
        {
            if (_db is null || characterId <= 0)
                return false;
            if (moves.Count == 0)
                return true;

            foreach (ItemPlacement move in moves)
            {
                if (move.OldSlot > ushort.MaxValue || move.NewSlot > ushort.MaxValue ||
                    (move.NewSpace != 0 && move.NewSpace != 1 && move.NewSpace != 7))
                {
                    return false;
                }
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            using (var update = Prepare(
                "UPDATE character_items SET item_space=?1,slot_index=?2 " +
                "WHERE character_id=?3 AND item_space=?4 AND slot_index=?5;"))
            {
                if (!update.IsValid)
                    return false;

                for (int phase = 0; phase < 2; phase++)
                {
                    foreach (ItemPlacement move in moves)
                    {
                        update.Reset();
                        update.BindInt(1, phase == 0 ? move.OldSpace : move.NewSpace);
                        update.BindInt64(2, phase == 0 ? -(long)move.OldSlot - 1L : move.NewSlot);
                        update.BindInt64(3, characterId);
                        update.BindInt(4, move.OldSpace);
                        update.BindInt64(5, phase == 0 ? move.OldSlot : -(long)move.OldSlot - 1L);

                        if (!update.StepDone() || Changes() != 1)
                            return false;
                    }
                }
            }

            return tx.Commit();
        }
    }

    /// <summary>
    /// 读取角色全部未过期物品列表，用于登录/选角同步（对应 character_inventory.cpp ListItems）。
    /// </summary>
    public List<CharacterItem> ListItems(long characterId)
    {
        lock (_mutex)
        {
            var items = new List<CharacterItem>();
            if (_db is null || characterId <= 0)
                return items;

            using var stmt = Prepare(
                "SELECT slot_index, item_key, item_count, durability, enhance_type, enhance_value,item_space,sealed,item_attr,expires_at,creature_uid,enchant_card, " +
                "EXISTS(SELECT 1 FROM character_creatures p WHERE p.character_id=character_items.character_id " +
                "AND p.creature_uid=character_items.creature_uid AND (p.no_charge!=0 OR p.stomach>=1)),quality_seed, " +
                "COALESCE((SELECT p.name FROM character_creatures p WHERE p.character_id=character_items.character_id " +
                "AND p.creature_uid=character_items.creature_uid),''),avatar_sockets " +
                "FROM character_items WHERE character_id=?1 AND (expires_at=0 OR expires_at>?2) ORDER BY item_space,slot_index;");
            if (!stmt.IsValid)
                return items;

            stmt.BindInt64(1, characterId);
            stmt.BindInt64(2, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

            while (stmt.StepRow())
            {
                string rawName = stmt.ColText(14);
                string creatureName = !string.IsNullOrEmpty(rawName) && ClientText.EncodeClientText(rawName, 30, out _)
                    ? rawName
                    : string.Empty;

                items.Add(new CharacterItem
                {
                    SlotIndex = (uint)stmt.ColInt(0),
                    ItemKey = (uint)stmt.ColInt(1),
                    ItemCount = (uint)stmt.ColInt(2),
                    Durability = (uint)stmt.ColInt(3),
                    EnhanceType = (uint)stmt.ColInt(4),
                    EnhanceValue = (uint)stmt.ColInt(5),
                    Space = stmt.ColByte(6),
                    Sealed = stmt.ColInt(7) != 0,
                    ItemAttr = stmt.ColByte(8),
                    ExpiresAt = stmt.ColInt64(9),
                    CreatureUid = stmt.ColUInt(10),
                    EnchantCard = stmt.ColUInt(11),
                    CreatureAlive = stmt.ColInt(12) != 0,
                    QualitySeed = stmt.ColInt64(13),
                    CreatureName = creatureName,
                    AvatarSockets = stmt.ColAvatarSockets(15),
                });
            }

            return items;
        }
    }

    /// <summary>
    /// 按角色 ID 与宠物实例 UID 读取单条宠物记录。
    /// </summary>
    public bool ReadCreature(long characterId, uint creatureUid, out CreatureRecord creature)
    {
        creature = new CreatureRecord();
        lock (_mutex)
        {
            if (_db is null || characterId <= 0 || creatureUid == 0)
                return false;

            using var query = Prepare(
                "SELECT creature_uid,item_key,experience,level,stomach,name,no_charge " +
                "FROM character_creatures WHERE character_id=?1 AND creature_uid=?2;");
            if (!query.IsValid)
                return false;

            query.BindInt64(1, characterId);
            query.BindInt64(2, creatureUid);
            if (!query.StepRow())
                return false;

            string rawName = query.ColText(5);
            string validName = !string.IsNullOrEmpty(rawName) && ClientText.EncodeClientText(rawName, 30, out _)
                ? rawName
                : string.Empty;

            creature = new CreatureRecord
            {
                Uid = query.ColUInt(0),
                ItemKey = query.ColUInt(1),
                Experience = query.ColUInt(2),
                Level = query.ColByte(3),
                Stomach = query.ColDouble(4),
                Name = validName,
                NoCharge = query.ColInt(6) != 0,
            };
            return true;
        }
    }

    /// <summary>
    /// 解除角色怪物攻城战败后的幽灵状态持久化记录（供和平之吼 2600010 使用）。
    /// </summary>
    public bool ClearVillageSiegeGhost(long characterId)
    {
        lock (_mutex)
        {
            if (_db is null || characterId <= 0 || !EnsureVillageSiegeSchemaLocked())
                return false;

            using var erase = Prepare("DELETE FROM character_village_siege_ghost WHERE character_id=?1;");
            if (!erase.IsValid)
                return false;
            erase.BindInt64(1, characterId);
            return erase.StepDone();
        }
    }

    /// <summary>
    /// 检查指定冷却分组在当前秒时间戳下是否仍处于冷却中。
    /// </summary>
    public bool IsTimedItemCooling(long characterId, long groupId, long nowSec)
    {
        lock (_mutex)
        {
            if (_db is null || characterId <= 0 || nowSec < 0)
                return false;

            using var cooling = Prepare(
                "SELECT 1 FROM character_timed_items WHERE character_id=?1 AND kind=0 AND group_id=?2 AND expires_at>?3 LIMIT 1;");
            if (!cooling.IsValid)
                return true;

            cooling.BindInt64(1, characterId);
            cooling.BindInt64(2, groupId);
            cooling.BindInt64(3, nowSec);
            return cooling.Step() == raw.SQLITE_ROW;
        }
    }

    /// <summary>
    /// 为已消耗的道具（如宠物饲料）写入冷却秒数与可选持续效果秒数。
    /// </summary>
    public bool RecordTimedItemCooldown(
        long characterId,
        uint itemId,
        long groupId,
        uint coolSeconds,
        long nowSec,
        uint effectSeconds = 0)
    {
        lock (_mutex)
        {
            if (_db is null || characterId <= 0 || itemId == 0 || nowSec < 0)
                return false;
            if (coolSeconds == 0 && effectSeconds == 0)
                return true;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            for (byte kind = 0; kind < 2; kind++)
            {
                uint seconds = kind != 0 ? effectSeconds : coolSeconds;
                if (seconds == 0)
                    continue;

                using var save = Prepare(
                    "INSERT INTO character_timed_items(character_id,item_id,kind,group_id,expires_at) VALUES(?1,?2,?3,?4,?5) " +
                    "ON CONFLICT(character_id,item_id,kind) DO UPDATE SET group_id=excluded.group_id,expires_at=MAX(expires_at,excluded.expires_at);");
                if (!save.IsValid)
                    return false;

                save.BindInt64(1, characterId);
                save.BindInt64(2, itemId);
                save.BindInt(3, kind);
                save.BindInt64(4, groupId);
                save.BindInt64(5, nowSec + seconds);
                if (!save.StepDone())
                    return false;
            }

            return tx.Commit();
        }
    }

    /// <summary>
    /// 原子校验冷却、校验背包槽位未过期道具、按需扣减 1 个堆叠数量（支持无限消耗品不扣减）并记录冷却与持续药剂效果。
    /// </summary>
    public bool ConsumeSlotWithTimedState(
        long characterId,
        byte space,
        ushort slot,
        uint itemId,
        uint expectedCount,
        bool unlimited,
        long groupId,
        uint coolSeconds,
        uint effectSeconds,
        long nowSec)
    {
        lock (_mutex)
        {
            bool validSlot = (space == 0 && slot is >= 3 and <= 231) ||
                             (space == 7 && slot is >= 189 and <= 237);
            if (_db is null || characterId <= 0 || !validSlot || itemId == 0 || expectedCount == 0 || nowSec < 0)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            using (var cooling = Prepare(
                "SELECT 1 FROM character_timed_items WHERE character_id=?1 AND kind=0 AND group_id=?2 AND expires_at>?3 LIMIT 1;"))
            {
                if (!cooling.IsValid)
                    return false;
                cooling.BindInt64(1, characterId);
                cooling.BindInt64(2, groupId);
                cooling.BindInt64(3, nowSec);
                if (cooling.Step() != raw.SQLITE_DONE)
                    return false;
            }

            if (unlimited)
            {
                using var verify = Prepare(
                    "SELECT 1 FROM character_items WHERE character_id=?1 AND item_space=?2 AND slot_index=?3 " +
                    "AND item_key=?4 AND item_count=?5 AND (expires_at=0 OR expires_at>?6);");
                if (!verify.IsValid)
                    return false;
                verify.BindInt64(1, characterId);
                verify.BindInt(2, space);
                verify.BindInt(3, slot);
                verify.BindInt64(4, itemId);
                verify.BindInt64(5, expectedCount);
                verify.BindInt64(6, nowSec);
                if (!verify.StepRow())
                    return false;
            }
            else
            {
                using var consume = Prepare(expectedCount == 1
                    ? "DELETE FROM character_items WHERE character_id=?1 AND item_space=?2 AND slot_index=?3 AND item_key=?4 AND item_count=?5 AND (expires_at=0 OR expires_at>?6);"
                    : "UPDATE character_items SET item_count=item_count-1 WHERE character_id=?1 AND item_space=?2 AND slot_index=?3 AND item_key=?4 AND item_count=?5 AND (expires_at=0 OR expires_at>?6);");
                if (!consume.IsValid)
                    return false;
                consume.BindInt64(1, characterId);
                consume.BindInt(2, space);
                consume.BindInt(3, slot);
                consume.BindInt64(4, itemId);
                consume.BindInt64(5, expectedCount);
                consume.BindInt64(6, nowSec);
                if (!consume.StepDone() || Changes() != 1)
                    return false;
            }

            for (byte kind = 0; kind < 2; kind++)
            {
                uint seconds = kind != 0 ? effectSeconds : coolSeconds;
                if (seconds == 0)
                    continue;

                using var save = Prepare(
                    "INSERT INTO character_timed_items(character_id,item_id,kind,group_id,expires_at) VALUES(?1,?2,?3,?4,?5) " +
                    "ON CONFLICT(character_id,item_id,kind) DO UPDATE SET group_id=excluded.group_id,expires_at=MAX(expires_at,excluded.expires_at);");
                if (!save.IsValid)
                    return false;

                save.BindInt64(1, characterId);
                save.BindInt64(2, itemId);
                save.BindInt(3, kind);
                save.BindInt64(4, groupId);
                save.BindInt64(5, nowSec + seconds);
                if (!save.StepDone())
                    return false;
            }

            return tx.Commit();
        }
    }
}
