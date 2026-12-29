using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// 装备修理报价与耐久上限查询回调委托（对应 equipment_repair.cpp RepairEquipment quote 参数）。
/// </summary>
public delegate bool RepairQuoteDelegate(CharacterItem item, out uint maxDurability, out uint cost);

public sealed partial class CharacterStore
{
    // ---------------- data/equipment_repair.cpp ----------------

    /// <summary>
    /// 修理单件或全身穿戴+快捷栏装备（对应 equipment_repair.cpp RepairEquipment）。
    /// 返回 0 表示成功，10 表示金币不足或溢出，17 表示目标物品不合法/已过期，19 表示数据库或状态错误。
    /// </summary>
    public byte RepairEquipment(
        long accountId,
        long characterId,
        byte space,
        ushort slot,
        RepairQuoteDelegate quote,
        List<CharacterItem> changed,
        out uint cost,
        out uint balance)
    {
        ArgumentNullException.ThrowIfNull(changed);

        lock (_mutex)
        {
            changed.Clear();
            cost = 0;
            balance = 0;

            if (_db is null || accountId <= 0 || characterId <= 0 || (space != 0 && space != 3) || quote is null)
                return 19;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return 19;

            byte Fail(byte error)
            {
                changed.Clear();
                return error;
            }

            long gold;
            using (var owner = Prepare("SELECT gold FROM characters WHERE character_id=?1 AND account_id=?2;"))
            {
                if (!owner.IsValid)
                    return Fail(19);
                owner.BindInt64(1, characterId);
                owner.BindInt64(2, accountId);
                if (!owner.StepRow())
                    return Fail(19);
                gold = owner.ColInt64(0);
                if (gold is < 0 or > int.MaxValue)
                    return Fail(19);
            }

            bool all = slot == ushort.MaxValue;
            ulong total = 0;
            int found = 0;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            using (var items = Prepare(all
                ? "SELECT item_space,slot_index,item_key,item_count,durability,enhance_type,enhance_value,expires_at " +
                  "FROM character_items WHERE character_id=?1 AND ((item_space=3 AND slot_index BETWEEN 0 AND 22) " +
                  "OR (item_space=0 AND slot_index BETWEEN 3 AND 8));"
                : "SELECT item_space,slot_index,item_key,item_count,durability,enhance_type,enhance_value,expires_at " +
                  "FROM character_items WHERE character_id=?1 AND item_space=?2 AND slot_index=?3;"))
            {
                if (!items.IsValid)
                    return Fail(19);

                items.BindInt64(1, characterId);
                if (!all)
                {
                    items.BindInt(2, space);
                    items.BindInt(3, slot);
                }

                int status;
                while ((status = items.Step()) == raw.SQLITE_ROW)
                {
                    found++;
                    var item = new CharacterItem
                    {
                        Space = items.ColByte(0),
                        SlotIndex = items.ColUInt(1),
                        ItemKey = items.ColUInt(2),
                        ItemCount = items.ColUInt(3),
                        Durability = items.ColUInt(4),
                        EnhanceType = items.ColUInt(5),
                        EnhanceValue = items.ColUInt(6),
                        ExpiresAt = items.ColInt64(7),
                    };

                    if (item.ExpiresAt != 0 && item.ExpiresAt <= now)
                    {
                        if (!all)
                            return Fail(17);
                        continue;
                    }

                    if (!quote(item, out uint maximum, out uint price))
                        return Fail(17);

                    if (maximum == 0)
                    {
                        if (!all)
                            return Fail(17);
                        continue;
                    }

                    if (maximum > ushort.MaxValue || item.ItemCount != 1 || item.Durability > maximum)
                        return Fail(17);

                    if (item.Durability == maximum)
                        continue;

                    total += price;
                    if (total > int.MaxValue)
                        return Fail(10);

                    item.Durability = maximum;
                    changed.Add(item);
                }

                if (status != raw.SQLITE_DONE || (!all && found != 1))
                    return Fail(17);
            }

            if (total > (ulong)gold)
                return Fail(10);

            using (var debit = Prepare(
                "UPDATE characters SET gold=gold-?3,updated_at=CURRENT_TIMESTAMP " +
                "WHERE character_id=?1 AND account_id=?2 AND gold>=?3;"))
            using (var update = Prepare(
                "UPDATE character_items SET durability=?4 " +
                "WHERE character_id=?1 AND item_space=?2 AND slot_index=?3 AND item_key=?5;"))
            {
                if (!debit.IsValid || !update.IsValid)
                    return Fail(19);

                debit.BindInt64(1, characterId);
                debit.BindInt64(2, accountId);
                debit.BindInt64(3, (long)total);
                if (!debit.StepDone() || Changes() != 1)
                    return Fail(19);

                foreach (CharacterItem item in changed)
                {
                    update.Reset();
                    update.BindInt64(1, characterId);
                    update.BindInt64(2, item.Space);
                    update.BindInt64(3, item.SlotIndex);
                    update.BindInt64(4, item.Durability);
                    update.BindInt64(5, item.ItemKey);
                    if (!update.StepDone() || Changes() != 1)
                        return Fail(19);
                }
            }

            if (!tx.Commit())
                return Fail(19);

            cost = (uint)total;
            balance = (uint)(gold - (long)total);
            return 0;
        }
    }

    // ---------------- data/equipment_enchant.cpp ----------------

    /// <summary>
    /// 使用附魔宝珠对主背包装备进行怪物卡片附魔（对应 equipment_enchant.cpp EnchantEquipment）。
    /// </summary>
    public bool EnchantEquipment(
        long accountId,
        long characterId,
        CharacterItem bead,
        CharacterItem equipment,
        uint card)
    {
        lock (_mutex)
        {
            bool validEquipSlot = (equipment.Space == 0 && equipment.SlotIndex >= 3 && bead.SlotIndex != equipment.SlotIndex) ||
                                  (equipment.Space == 3 && equipment.SlotIndex <= 22);
            if (_db is null ||
                bead is null ||
                equipment is null ||
                accountId <= 0 ||
                characterId <= 0 ||
                card == 0 ||
                card > int.MaxValue ||
                bead.Space != 0 ||
                bead.SlotIndex < 3 ||
                !validEquipSlot ||
                bead.ItemCount == 0 ||
                equipment.ItemCount == 0 ||
                bead.CreatureUid != 0 ||
                equipment.CreatureUid != 0)
            {
                return false;
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            using (var verify = Prepare(
                "SELECT 1 FROM character_items i JOIN characters c ON c.character_id=i.character_id " +
                "WHERE c.account_id=?1 AND i.character_id=?2 AND i.item_space=?13 AND i.slot_index=?3 " +
                "AND i.item_key=?4 AND i.item_count=?5 AND i.durability=?6 AND i.enhance_type=?7 " +
                "AND i.enhance_value=?8 AND i.sealed=?9 AND i.item_attr=?10 AND i.expires_at=?11 " +
                "AND i.creature_uid=0 AND i.enchant_card=?12 AND (i.expires_at=0 OR i.expires_at>CAST(strftime('%s','now') AS INTEGER));"))
            {
                if (!verify.IsValid)
                    return false;

                CharacterItem[] pair = [bead, equipment];
                foreach (CharacterItem item in pair)
                {
                    verify.Reset();
                    ReadOnlySpan<long> values =
                    [
                        accountId,
                        characterId,
                        item.SlotIndex,
                        item.ItemKey,
                        item.ItemCount,
                        item.Durability,
                        item.EnhanceType,
                        item.EnhanceValue,
                        item.Sealed ? 1L : 0L,
                        item.ItemAttr,
                        item.ExpiresAt,
                        item.EnchantCard,
                        item.Space,
                    ];

                    for (int i = 0; i < values.Length; i++)
                        verify.BindInt64(i + 1, values[i]);

                    if (!verify.StepRow())
                        return false;
                }
            }

            using (var consume = Prepare(bead.ItemCount == 1
                ? "DELETE FROM character_items WHERE character_id=?1 AND item_space=0 AND slot_index=?2;"
                : "UPDATE character_items SET item_count=item_count-1 WHERE character_id=?1 AND item_space=0 AND slot_index=?2;"))
            using (var update = Prepare(
                "UPDATE character_items SET enchant_card=?3 WHERE character_id=?1 AND item_space=?4 AND slot_index=?2;"))
            {
                if (!consume.IsValid || !update.IsValid)
                    return false;

                consume.BindInt64(1, characterId);
                consume.BindInt64(2, bead.SlotIndex);
                if (!consume.StepDone() || Changes() != 1)
                    return false;

                update.BindInt64(1, characterId);
                update.BindInt64(2, equipment.SlotIndex);
                update.BindInt64(3, card);
                update.BindInt(4, equipment.Space);
                if (!update.StepDone() || Changes() != 1)
                    return false;
            }

            return tx.Commit();
        }
    }
}
