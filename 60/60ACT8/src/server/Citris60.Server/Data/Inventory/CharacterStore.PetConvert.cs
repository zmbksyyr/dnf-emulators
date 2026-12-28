namespace Citris60.Server;

public sealed partial class CharacterStore
{
    /// <summary>
    /// 2026-12-22 s182 宠物转化：原子删除宠物栏(space=7, slot 0..139) 1 件宠物/宠物蛋（含已孵化宠物 creature_uid≠0）
    /// + 同一事务内发放灿烂的宇宙灵魂。TradeItemsLocked 的 expected 只放行 space7 的 140..188 宠物装备且 creature_uid=0，
    /// 所以这里单独删行（触发器 remove_inventory_creature 会一并清掉 character_creatures / 饲料效果），发货复用 TradeItemsLocked(transaction:false)。
    /// </summary>
    internal StoreItemResult ConvertPetItem(
        long characterId,
        CharacterItem expected,
        IReadOnlyList<QuestItemGrant> grants,
        List<CharacterItem> delivered,
        List<CharacterItem> consumed,
        out uint balance)
    {
        balance = 0;
        if (consumed is null || delivered is null)
            return StoreItemResult.Invalid;
        consumed.Clear();
        delivered.Clear();
        if (_db is null || expected is null || grants is null)
            return StoreItemResult.Invalid;
        if (characterId <= 0 || expected.Space != 7 || expected.SlotIndex > 139 || expected.ItemKey == 0 || expected.ItemCount != 1)
            return StoreItemResult.Invalid;

        lock (_mutex)
        {
            if (_db is null)
                return StoreItemResult.DatabaseError;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return StoreItemResult.DatabaseError;

            using (var remove = Prepare(
                "DELETE FROM character_items WHERE character_id=?1 AND item_space=7 AND slot_index=?2 AND item_key=?3 " +
                "AND item_count=1 AND creature_uid=?4 AND expires_at=?5;"))
            {
                if (!remove.IsValid)
                    return StoreItemResult.DatabaseError;
                remove.BindInt64(1, characterId);
                remove.BindInt64(2, expected.SlotIndex);
                remove.BindInt64(3, expected.ItemKey);
                remove.BindInt64(4, expected.CreatureUid);
                remove.BindInt64(5, expected.ExpiresAt);
                if (!remove.StepDone())
                    return StoreItemResult.DatabaseError;
                if (Changes() != 1)
                    return StoreItemResult.Invalid;
            }

            CharacterItem taken = expected.Clone();
            taken.ItemCount = 1;
            consumed.Add(taken);

            var unusedConsumed = new List<CharacterItem>();
            StoreItemResult granted = TradeItemsLocked(
                characterId, [], [], [], 0, 0, grants, delivered, unusedConsumed, out balance, null, false);
            if (granted != StoreItemResult.Ok)
                return granted;

            if (!tx.Commit())
                return StoreItemResult.DatabaseError;
            return StoreItemResult.Ok;
        }
    }

    /// <summary>
    /// 2026-12-23 s192 一键转化（批量）：同一事务内删多件宠物栏(space=7, slot 0..139) 宠物/宠物蛋
    /// + 一次性发放合并后的灿烂的宇宙灵魂。任意一件不匹配（已被转化/移动）则整批回滚。
    /// </summary>
    internal StoreItemResult ConvertPetItems(
        long characterId,
        IReadOnlyList<CharacterItem> expected,
        IReadOnlyList<QuestItemGrant> grants,
        List<CharacterItem> delivered,
        List<CharacterItem> consumed,
        out uint balance)
    {
        balance = 0;
        if (consumed is null || delivered is null)
            return StoreItemResult.Invalid;
        consumed.Clear();
        delivered.Clear();
        if (_db is null || expected is null || grants is null)
            return StoreItemResult.Invalid;
        if (characterId <= 0 || expected.Count == 0 || expected.Count > 100)
            return StoreItemResult.Invalid;

        lock (_mutex)
        {
            if (_db is null)
                return StoreItemResult.DatabaseError;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return StoreItemResult.DatabaseError;

            for (int i = 0; i < expected.Count; i++)
            {
                CharacterItem e = expected[i];
                if (e is null || e.Space != 7 || e.SlotIndex > 139 || e.ItemKey == 0 || e.ItemCount != 1)
                    return StoreItemResult.Invalid;
                using (var remove = Prepare(
                    "DELETE FROM character_items WHERE character_id=?1 AND item_space=7 AND slot_index=?2 AND item_key=?3 " +
                    "AND item_count=1 AND creature_uid=?4 AND expires_at=?5;"))
                {
                    if (!remove.IsValid)
                        return StoreItemResult.DatabaseError;
                    remove.BindInt64(1, characterId);
                    remove.BindInt64(2, e.SlotIndex);
                    remove.BindInt64(3, e.ItemKey);
                    remove.BindInt64(4, e.CreatureUid);
                    remove.BindInt64(5, e.ExpiresAt);
                    if (!remove.StepDone())
                        return StoreItemResult.DatabaseError;
                    if (Changes() != 1)
                        return StoreItemResult.Invalid;
                }

                CharacterItem taken = e.Clone();
                taken.ItemCount = 1;
                consumed.Add(taken);
            }

            var unusedConsumed = new List<CharacterItem>();
            StoreItemResult granted = TradeItemsLocked(
                characterId, [], [], [], 0, 0, grants, delivered, unusedConsumed, out balance, null, false);
            if (granted != StoreItemResult.Ok)
                return granted;

            if (!tx.Commit())
                return StoreItemResult.DatabaseError;
            return StoreItemResult.Ok;
        }
    }
}