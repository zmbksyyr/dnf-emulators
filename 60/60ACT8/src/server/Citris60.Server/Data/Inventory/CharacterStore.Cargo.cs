using SQLitePCL;

namespace Citris60.Server;

public sealed partial class CharacterStore
{
    // ---------------- data/character_cargo.cpp ----------------

    /// <summary>
    /// 角色背包与个人仓库间转移物品（非堆叠装备直接原地移动行以使装备锁触发器自动跟随，对应 character_cargo.cpp MoveCargoItem）。
    /// </summary>
    public bool MoveCargoItem(
        long account,
        long character,
        CharacterItem expected,
        uint amount,
        QuestItemGrant destination,
        out uint slot,
        List<CharacterItem>? storedOut = null)
    {
        slot = 0;
        storedOut?.Clear();

        lock (_mutex)
        {
            if (_db is null ||
                expected is null ||
                destination is null ||
                account <= 0 ||
                character <= 0 ||
                amount == 0 ||
                amount > expected.ItemCount ||
                !((expected.Space == 0 && destination.Item.Space == 2) ||
                  (expected.Space == 2 && destination.Item.Space == 0)) ||
                expected.ItemKey != destination.Item.ItemKey ||
                expected.CreatureUid != 0 ||
                (!destination.Stackable && amount != 1))
            {
                return false;
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            uint capacity;
            using (var owner = Prepare("SELECT cargo_capacity FROM characters WHERE character_id=?1 AND account_id=?2;"))
            {
                if (!owner.IsValid)
                    return false;
                owner.BindInt64(1, character);
                owner.BindInt64(2, account);
                if (!owner.StepRow())
                    return false;

                capacity = (uint)owner.ColInt(0);
                if (expected.Space == 2 && expected.SlotIndex >= capacity)
                    return false;
                if (destination.Begin > destination.End ||
                    destination.End > ushort.MaxValue ||
                    (destination.Item.Space == 2 && destination.End >= capacity))
                {
                    return false;
                }
            }

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            // A66 exchange_interspace 保留完整装备实例，直接更新空间与槽位使装备锁触发器自动联动迁移
            if (!destination.Stackable)
            {
                if (destination.Begin > destination.End || expected.ItemCount != amount)
                    return false;

                uint targetSlot = uint.MaxValue;
                using (var occupied = Prepare(
                    "SELECT 1 FROM character_items WHERE character_id=?1 AND item_space=?2 AND slot_index=?3;"))
                {
                    if (!occupied.IsValid)
                        return false;

                    bool Available(uint candidate)
                    {
                        occupied.Reset();
                        occupied.BindInt64(1, character);
                        occupied.BindInt(2, destination.Item.Space);
                        occupied.BindInt64(3, candidate);
                        return occupied.Step() == raw.SQLITE_DONE;
                    }

                    if (destination.Item.Space == 2 &&
                        destination.Item.SlotIndex >= destination.Begin &&
                        destination.Item.SlotIndex <= destination.End &&
                        Available(destination.Item.SlotIndex))
                    {
                        targetSlot = destination.Item.SlotIndex;
                    }
                    else
                    {
                        for (uint candidate = destination.Begin; candidate <= destination.End; candidate++)
                        {
                            if (Available(candidate))
                            {
                                targetSlot = candidate;
                                break;
                            }
                        }
                    }
                }

                if (targetSlot == uint.MaxValue)
                    return false;

                using (var move = Prepare(
                    "UPDATE character_items SET item_space=?1,slot_index=?2 WHERE character_id=?3 " +
                    "AND item_space=?4 AND slot_index=?5 AND item_key=?6 AND item_count=?7 AND durability=?8 " +
                    "AND enhance_type=?9 AND enhance_value=?10 AND sealed=?11 AND item_attr=?12 AND expires_at=?13 " +
                    "AND enchant_card=?14 AND quality_seed=?15 AND creature_uid=0 AND (expires_at=0 OR expires_at>?16);"))
                {
                    if (!move.IsValid)
                        return false;

                    ReadOnlySpan<long> snapshot =
                    [
                        destination.Item.Space,
                        targetSlot,
                        character,
                        expected.Space,
                        expected.SlotIndex,
                        expected.ItemKey,
                        expected.ItemCount,
                        expected.Durability,
                        expected.EnhanceType,
                        expected.EnhanceValue,
                        expected.Sealed ? 1L : 0L,
                        expected.ItemAttr,
                        expected.ExpiresAt,
                        expected.EnchantCard,
                        expected.QualitySeed,
                        now,
                    ];

                    for (int i = 0; i < snapshot.Length; i++)
                        move.BindInt64(i + 1, snapshot[i]);

                    if (!move.StepDone() || Changes() != 1)
                        return false;
                }

                if (!tx.Commit())
                    return false;

                slot = targetSlot;
                if (storedOut is not null)
                {
                    CharacterItem movedSingle = expected.Clone();
                    movedSingle.Space = destination.Item.Space;
                    movedSingle.SlotIndex = targetSlot;
                    storedOut.Add(movedSingle);
                }
                return true;
            }

            using (var remove = Prepare(
                "UPDATE character_items SET item_count=item_count-?1 WHERE character_id=?2 " +
                "AND item_space=?3 AND slot_index=?4 AND item_key=?5 AND item_count=?6 AND durability=?7 " +
                "AND enhance_type=?8 AND enhance_value=?9 AND sealed=?10 AND item_attr=?11 AND expires_at=?12 " +
                "AND enchant_card=?13 AND creature_uid=0 AND quality_seed=?15 AND (expires_at=0 OR expires_at>?14);"))
            {
                if (!remove.IsValid)
                    return false;

                ReadOnlySpan<long> values =
                [
                    amount,
                    character,
                    expected.Space,
                    expected.SlotIndex,
                    expected.ItemKey,
                    expected.ItemCount,
                    expected.Durability,
                    expected.EnhanceType,
                    expected.EnhanceValue,
                    expected.Sealed ? 1L : 0L,
                    expected.ItemAttr,
                    expected.ExpiresAt,
                    expected.EnchantCard,
                    now,
                ];

                for (int i = 0; i < values.Length; i++)
                    remove.BindInt64(i + 1, values[i]);
                remove.BindInt64(15, expected.QualitySeed);

                if (!remove.StepDone() || Changes() != 1)
                    return false;
            }

            using (var empty = Prepare(
                "DELETE FROM character_items WHERE character_id=?1 AND item_space=?2 AND slot_index=?3 AND item_count=0;"))
            {
                if (!empty.IsValid)
                    return false;
                empty.BindInt64(1, character);
                empty.BindInt(2, expected.Space);
                empty.BindInt64(3, expected.SlotIndex);
                if (!empty.StepDone())
                    return false;
            }

            CharacterItem item = expected.Clone();
            item.Space = destination.Item.Space;
            item.ItemCount = amount;

            uint preferredSlot = destination.Item.Space == 2 ? destination.Item.SlotIndex : uint.MaxValue;
            var storedRows = new List<CharacterItem>();
            if (StoreItemSplitLocked(
                    character, item, destination.Begin, destination.End, destination.Stackable,
                    destination.StackLimit, storedRows, destination.ExtraStackBegin, destination.ExtraStackEnd,
                    preferredSlot) != StoreItemResult.Ok ||
                storedRows.Count == 0)
            {
                return false;
            }

            if (!tx.Commit())
                return false;

            slot = storedRows[0].SlotIndex;
            storedOut?.AddRange(storedRows);
            return true;
        }
    }
}
