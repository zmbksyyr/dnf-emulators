using System.Runtime.CompilerServices;
using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// 个人商店（驴子摆摊）上架托管、收摊退回、崩溃恢复与摊位购买结算持久化（对应 data/private_store_inventory.cpp、data/private_store_purchase.cpp）。
/// </summary>
public sealed partial class CharacterStore
{
    internal bool EnsurePrivateStoreSchemaLocked()
    {
        if (_schemasReady)
            return _db is not null;

        if (_db is null ||
            !Exec("CREATE TABLE IF NOT EXISTS private_store_items(" +
                  "id INTEGER PRIMARY KEY AUTOINCREMENT,character_id INTEGER NOT NULL REFERENCES characters(character_id) ON DELETE CASCADE," +
                  "store_slot INTEGER NOT NULL,price INTEGER NOT NULL CHECK(price>0),space INTEGER NOT NULL," +
                  "item INTEGER NOT NULL,count INTEGER NOT NULL CHECK(count>0),durability INTEGER NOT NULL," +
                  "enhance_type INTEGER NOT NULL,enhance_value INTEGER NOT NULL,sealed INTEGER NOT NULL,attr INTEGER NOT NULL," +
                  "expires_at INTEGER NOT NULL,enchant_card INTEGER NOT NULL,bag_begin INTEGER NOT NULL,bag_end INTEGER NOT NULL," +
                  "stackable INTEGER NOT NULL,stack_limit INTEGER NOT NULL,extra_begin INTEGER NOT NULL,extra_end INTEGER NOT NULL," +
                  "UNIQUE(character_id,store_slot));"))
        {
            return false;
        }

        if (!HasColumn("private_store_items", "avatar_sockets") &&
            !Exec("ALTER TABLE private_store_items ADD COLUMN avatar_sockets BLOB NOT NULL DEFAULT X'000000000000000000000000000000000000000000000000000000000000' CHECK(length(avatar_sockets)=30);"))
        {
            return false;
        }

        return HasColumn("private_store_items", "quality_seed") ||
               Exec("ALTER TABLE private_store_items ADD COLUMN quality_seed INTEGER NOT NULL DEFAULT -1 CHECK(quality_seed BETWEEN -1 AND 2147483647);");
    }

    public StoreItemResult OpenPrivateStore(
        long account,
        long character,
        IReadOnlyList<CharacterItem> expected,
        IReadOnlyList<QuestItemGrant> grants,
        IReadOnlyList<ushort> slots,
        IReadOnlyList<uint> prices,
        List<CharacterItem> consumed)
    {
        if (consumed is null)
            return StoreItemResult.Invalid;

        lock (_mutex)
        {
            consumed.Clear();
            if (_db is null ||
                account <= 0 ||
                character <= 0 ||
                expected is null ||
                grants is null ||
                slots is null ||
                prices is null ||
                expected.Count == 0 ||
                expected.Count > 14 ||
                expected.Count != grants.Count ||
                slots.Count != expected.Count ||
                prices.Count != expected.Count)
            {
                return StoreItemResult.Invalid;
            }

            if (!EnsurePrivateStoreSchemaLocked())
                return StoreItemResult.DatabaseError;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return StoreItemResult.DatabaseError;

            StoreItemResult Fail(StoreItemResult error)
            {
                consumed.Clear();
                return error;
            }

            using var owner = Prepare(
                "SELECT 1 FROM characters c WHERE c.account_id=?1 AND c.character_id=?2 " +
                "AND EXISTS(SELECT 1 FROM account_premiums p WHERE p.account_id=c.account_id AND p.service_id IN(8,29) AND p.expires_at>CAST(strftime('%s','now') AS INTEGER)) " +
                "AND NOT EXISTS(SELECT 1 FROM private_store_items i WHERE i.character_id=c.character_id);");
            if (!owner.IsValid)
                return Fail(StoreItemResult.DatabaseError);

            owner.BindInt64(1, account);
            owner.BindInt64(2, character);
            if (!owner.StepRow())
                return Fail(StoreItemResult.Invalid);
            owner.Reset();

            var usedSlots = new HashSet<ushort>();
            var sources = new HashSet<(byte Space, uint Slot)>();
            var amounts = new List<uint>(expected.Count);
            var expectedList = expected as List<CharacterItem> ?? [.. expected];
            ulong total = 0;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            Span<byte> socketScratch = stackalloc byte[30];

            for (int i = 0; i < expected.Count; i++)
            {
                CharacterItem original = expected[i];
                QuestItemGrant grant = grants[i];
                if (original is null || grant?.Item is null)
                    return Fail(StoreItemResult.Invalid);

                CharacterItem item = grant.Item;
                if (slots[i] >= 14 ||
                    !usedSlots.Add(slots[i]) ||
                    !sources.Add((original.Space, original.SlotIndex)) ||
                    prices[i] == 0 ||
                    item.ItemCount == 0 ||
                    item.ItemCount > original.ItemCount ||
                    item.CreatureUid != 0 ||
                    (item.Space != 0 && item.Space != 1 && item.Space != 7) ||
                    item.ItemKey != original.ItemKey ||
                    item.Space != original.Space ||
                    item.Durability != original.Durability ||
                    item.EnhanceType != original.EnhanceType ||
                    item.EnhanceValue != original.EnhanceValue ||
                    item.Sealed != original.Sealed ||
                    item.ItemAttr != original.ItemAttr ||
                    item.ExpiresAt != original.ExpiresAt ||
                    item.EnchantCard != original.EnchantCard ||
                    item.QualitySeed != original.QualitySeed ||
                    !AvatarSocketsEqual(item.AvatarSockets, original.AvatarSockets) ||
                    (!grant.Stackable && item.ItemCount != 1) ||
                    grant.StackLimit == 0 ||
                    grant.Begin > grant.End ||
                    (item.ExpiresAt != 0 && item.ExpiresAt <= now))
                {
                    return Fail(StoreItemResult.Invalid);
                }

                total += (ulong)prices[i] * item.ItemCount;
                if (total > int.MaxValue)
                    return Fail(StoreItemResult.Invalid);

                using var insert = Prepare(
                    "INSERT INTO private_store_items(character_id,store_slot,price,space,item,count,durability," +
                    "enhance_type,enhance_value,sealed,attr,expires_at,enchant_card,bag_begin,bag_end,stackable,stack_limit,extra_begin,extra_end,quality_seed,avatar_sockets) " +
                    "VALUES(?1,?2,?3,?4,?5,?6,?7,?8,?9,?10,?11,?12,?13,?14,?15,?16,?17,?18,?19,?20,?21);");
                if (!insert.IsValid)
                    return Fail(StoreItemResult.DatabaseError);

                ReadOnlySpan<long> values =
                [
                    character,
                    slots[i],
                    prices[i],
                    item.Space,
                    item.ItemKey,
                    item.ItemCount,
                    item.Durability,
                    item.EnhanceType,
                    item.EnhanceValue,
                    item.Sealed ? 1L : 0L,
                    item.ItemAttr,
                    item.ExpiresAt,
                    item.EnchantCard,
                    grant.Begin,
                    grant.End,
                    grant.Stackable ? 1L : 0L,
                    grant.StackLimit,
                    grant.ExtraStackBegin,
                    grant.ExtraStackEnd,
                    item.QualitySeed,
                ];

                for (int column = 0; column < values.Length; column++)
                    insert.BindInt64(column + 1, values[column]);

                insert.BindBlob(21, GetAvatarSocketsSpan(item.AvatarSockets, socketScratch));
                if (!insert.StepDone())
                    return Fail(StoreItemResult.DatabaseError);

                amounts.Add(item.ItemCount);
            }

            StoreItemResult result = DeductCommercialItemsLocked(character, expectedList, amounts, 0, consumed, out _);
            if (result != StoreItemResult.Ok)
                return Fail(result);
            if (!tx.Commit())
                return Fail(StoreItemResult.DatabaseError);

            return StoreItemResult.Ok;
        }
    }

    public bool ClosePrivateStore(long character, List<CharacterItem> returned)
    {
        if (returned is null)
            return false;

        lock (_mutex)
            return _db is not null && character > 0 && EnsurePrivateStoreSchemaLocked() && ClosePrivateStoreLocked(character, returned);
    }

    internal bool ClosePrivateStoreLocked(long character, List<CharacterItem> returned, bool recovery = false)
    {
        if (returned is null)
            return false;

        returned.Clear();
        using var sp = Savepoint("close_private_store");
        if (!sp.Ok)
            return false;

        bool Fail()
        {
            returned.Clear();
            return false;
        }

        using var query = Prepare(
            "SELECT id,space,item,count,durability,enhance_type,enhance_value,sealed,attr,expires_at,enchant_card," +
            "bag_begin,bag_end,stackable,stack_limit,extra_begin,extra_end,quality_seed,avatar_sockets FROM private_store_items WHERE character_id=?1 ORDER BY store_slot;");
        if (!query.IsValid)
            return Fail();

        query.BindInt64(1, character);
        var rows = new List<(long Id, QuestItemGrant Grant)>();
        int status;
        while ((status = query.Step()) == raw.SQLITE_ROW)
        {
            var grant = new QuestItemGrant
            {
                Begin = query.ColUInt(11),
                End = query.ColUInt(12),
                Stackable = query.ColInt(13) != 0,
                StackLimit = query.ColUInt(14),
                ExtraStackBegin = query.ColUInt(15),
                ExtraStackEnd = query.ColUInt(16),
            };
            CharacterItem item = grant.Item;
            item.Space = query.ColByte(1);
            item.ItemKey = query.ColUInt(2);
            item.ItemCount = query.ColUInt(3);
            item.Durability = query.ColUInt(4);
            item.EnhanceType = query.ColUInt(5);
            item.EnhanceValue = query.ColUInt(6);
            item.Sealed = query.ColInt(7) != 0;
            item.ItemAttr = query.ColByte(8);
            item.ExpiresAt = query.ColInt64(9);
            item.EnchantCard = query.ColUInt(10);
            item.QualitySeed = query.ColInt64(17);
            item.AvatarSockets = query.ColAvatarSockets(18);
            rows.Add((query.ColInt64(0), grant));
        }

        if (status != raw.SQLITE_DONE)
            return Fail();
        query.Reset();

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var (rowId, grant) in rows)
        {
            CharacterItem item = grant.Item;
            if (item.ExpiresAt != 0 && item.ExpiresAt <= now)
                continue;

            var itemAdded = new List<CharacterItem>();
            StoreItemResult result = recovery
                ? StoreItemResult.Full
                : StoreSocialItemSplitLocked(
                    character, item, grant.Begin, grant.End, grant.Stackable, grant.StackLimit,
                    itemAdded, grant.ExtraStackBegin, grant.ExtraStackEnd,
                    goldCredit: 0, goldCost: 0, updateGold: false, out _);

            if (result == StoreItemResult.Full)
            {
                var mail = new MailAttachment
                {
                    Item = item,
                    Sender = "Private store",
                    Subject = "Unsold item returned",
                };
                if (!CreateSystemMailLocked(character, $"private-store-return:{rowId}", mail))
                    return Fail();
            }
            else if (result != StoreItemResult.Ok)
            {
                return Fail();
            }
            else
            {
                returned.AddRange(itemAdded);
            }
        }

        using var erase = Prepare("DELETE FROM private_store_items WHERE character_id=?1;");
        if (!erase.IsValid)
            return Fail();
        erase.BindInt64(1, character);
        if (!erase.StepDone() || !sp.Release())
            return Fail();

        return true;
    }

    internal bool RecoverPrivateStoresLocked()
    {
        if (!EnsurePrivateStoreSchemaLocked())
            return false;

        using var query = Prepare("SELECT DISTINCT character_id FROM private_store_items;");
        if (!query.IsValid)
            return false;

        var owners = new List<long>();
        int status;
        while ((status = query.Step()) == raw.SQLITE_ROW)
            owners.Add(query.ColInt64(0));

        if (status != raw.SQLITE_DONE)
            return false;
        query.Reset();

        var returned = new List<CharacterItem>();
        foreach (long owner in owners)
        {
            if (!ClosePrivateStoreLocked(owner, returned, recovery: true))
                return false;
        }
        return true;
    }

    public byte BuyPrivateStore(
        long buyerAccount,
        long buyer,
        long sellerAccount,
        long seller,
        ushort slot,
        uint quantity,
        byte feePercent,
        IReadOnlyList<uint> goldLimits,
        List<CharacterItem> received,
        out uint buyerGold,
        out uint sellerGold,
        out uint gross,
        out uint fee,
        out uint remaining)
    {
        if (goldLimits is null)
        {
            received?.Clear();
            buyerGold = sellerGold = gross = fee = remaining = 0;
            return 3;
        }

        Span<uint> buf = goldLimits.Count <= 256 ? stackalloc uint[goldLimits.Count] : new uint[goldLimits.Count];
        for (int i = 0; i < goldLimits.Count; i++)
            buf[i] = goldLimits[i];

        return BuyPrivateStore(
            buyerAccount, buyer, sellerAccount, seller, slot, quantity, feePercent,
            (ReadOnlySpan<uint>)buf, received, out buyerGold, out sellerGold, out gross, out fee, out remaining);
    }

    [OverloadResolutionPriority(1)]
    public byte BuyPrivateStore(
        long buyerAccount,
        long buyer,
        long sellerAccount,
        long seller,
        ushort slot,
        uint quantity,
        byte feePercent,
        ReadOnlySpan<uint> goldLimits,
        List<CharacterItem> received,
        out uint buyerGold,
        out uint sellerGold,
        out uint gross,
        out uint fee,
        out uint remaining)
    {
        buyerGold = sellerGold = gross = fee = remaining = 0;
        if (received is null)
            return 3;

        lock (_mutex)
        {
            received.Clear();
            if (_db is null ||
                buyerAccount <= 0 ||
                sellerAccount <= 0 ||
                buyer <= 0 ||
                seller <= 0 ||
                buyer == seller ||
                slot >= 14 ||
                quantity == 0 ||
                quantity > int.MaxValue ||
                feePercent > 100)  // s258：活动 29 交易手续费可叠加到 0..100
            {
                return 3;
            }

            if (!EnsurePrivateStoreSchemaLocked())
                return 3;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return 3;

            byte Fail(byte error)
            {
                received.Clear();
                return error;
            }

            using var owners = Prepare(
                "SELECT b.gold,s.gold,s.level FROM characters b JOIN characters s ON s.character_id=?3 " +
                "WHERE b.character_id=?1 AND b.account_id=?2 AND s.account_id=?4 AND EXISTS(" +
                "SELECT 1 FROM account_premiums p WHERE p.account_id=s.account_id AND p.service_id IN(8,29) AND p.expires_at>CAST(strftime('%s','now') AS INTEGER));");
            if (!owners.IsValid)
                return Fail(3);

            owners.BindInt64(1, buyer);
            owners.BindInt64(2, buyerAccount);
            owners.BindInt64(3, seller);
            owners.BindInt64(4, sellerAccount);
            if (!owners.StepRow())
                return Fail(3);

            long buyerBefore = owners.ColInt64(0);
            long sellerBefore = owners.ColInt64(1);
            int sellerLevel = owners.ColInt(2);
            if (sellerLevel < 1 || sellerLevel >= goldLimits.Length || goldLimits[sellerLevel] == 0)
                return Fail(22);
            owners.Reset();

            using var row = Prepare(
                "SELECT price,space,item,count,durability,enhance_type,enhance_value,sealed,attr," +
                "expires_at,enchant_card,bag_begin,bag_end,stackable,stack_limit,extra_begin,extra_end,quality_seed,avatar_sockets " +
                "FROM private_store_items WHERE character_id=?1 AND store_slot=?2 AND (expires_at=0 OR expires_at>CAST(strftime('%s','now') AS INTEGER));");
            if (!row.IsValid)
                return Fail(3);

            row.BindInt64(1, seller);
            row.BindInt(2, slot);
            if (!row.StepRow())
                return Fail(57);

            long price = row.ColInt64(0);
            long available = row.ColInt64(3);
            if (price <= 0 || price > int.MaxValue || available < quantity || available > int.MaxValue)
                return Fail(57);

            var grant = new QuestItemGrant
            {
                Begin = row.ColUInt(11),
                End = row.ColUInt(12),
                Stackable = row.ColInt(13) != 0,
                StackLimit = row.ColUInt(14),
                ExtraStackBegin = row.ColUInt(15),
                ExtraStackEnd = row.ColUInt(16),
            };
            CharacterItem item = grant.Item;
            item.Space = row.ColByte(1);
            item.ItemKey = row.ColUInt(2);
            item.ItemCount = quantity;
            item.Durability = row.ColUInt(4);
            item.EnhanceType = row.ColUInt(5);
            item.EnhanceValue = row.ColUInt(6);
            item.Sealed = row.ColInt(7) != 0;
            item.ItemAttr = row.ColByte(8);
            item.ExpiresAt = row.ColInt64(9);
            item.EnchantCard = row.ColUInt(10);
            item.QualitySeed = row.ColInt64(17);
            item.AvatarSockets = row.ColAvatarSockets(18);
            row.Reset();

            if ((item.Space != 0 && item.Space != 1 && item.Space != 7) || (!grant.Stackable && quantity != 1))
                return Fail(57);

            ulong total = (ulong)price * quantity;
            if (total > int.MaxValue || sellerBefore < 0 || (ulong)sellerBefore + total > goldLimits[sellerLevel])
                return Fail(22);
            if (buyerBefore < (long)total)
                return Fail(10);

            uint commission = (uint)(total * feePercent / 100UL);
            var delivered = new List<CharacterItem>();
            var unused = new List<CharacterItem>();
            var grantsList = new List<QuestItemGrant>(1) { grant };

            StoreItemResult result = TradeItemsLocked(buyer, [], [], [], (uint)total, 0, grantsList, delivered, unused, out uint buyerBalance, null, false);
            if (result != StoreItemResult.Ok)
                return Fail(result == StoreItemResult.Full ? (byte)4 : (byte)3);

            var noItems = new List<CharacterItem>();
            result = TradeItemsLocked(seller, [], [], [], 0, (uint)total - commission, [], noItems, unused, out uint sellerBalance, null, false);
            if (result != StoreItemResult.Ok)
                return Fail(22);

            using var reduce = Prepare(available == quantity
                ? "DELETE FROM private_store_items WHERE character_id=?1 AND store_slot=?2 AND count=?3;"
                : "UPDATE private_store_items SET count=count-?4 WHERE character_id=?1 AND store_slot=?2 AND count=?3;");
            if (!reduce.IsValid)
                return Fail(3);

            reduce.BindInt64(1, seller);
            reduce.BindInt(2, slot);
            reduce.BindInt64(3, available);
            if (available != quantity)
                reduce.BindInt64(4, quantity);

            if (!reduce.StepDone() || Changes() != 1 || !tx.Commit())
                return Fail(3);

            received.AddRange(delivered);
            buyerGold = buyerBalance;
            sellerGold = sellerBalance;
            gross = (uint)total;
            fee = commission;
            remaining = (uint)(available - quantity);
            return 0;
        }
    }

    /// <summary>
    /// 支持主背包（Space == 0）与宠物栏（Space == 7，CreatureUid == 0）同个人仓库（Space == 2）互转物品。
    /// 非堆叠装备/宠物装备/未孵化蛋采用原地迁移保留锁状态，堆叠道具支持合并与优选格。
    /// </summary>
    internal bool MoveCargoOrPetItem(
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
        if (expected is null || destination?.Item is null)
            return false;

        if ((expected.Space == 0 && destination.Item.Space == 2) ||
            (expected.Space == 2 && destination.Item.Space == 0))
        {
            return MoveCargoItem(account, character, expected, amount, destination, out slot, storedOut);
        }

        lock (_mutex)
        {
            if (_db is null ||
                account <= 0 ||
                character <= 0 ||
                amount == 0 ||
                amount > expected.ItemCount ||
                !((expected.Space == 7 && destination.Item.Space == 2) ||
                  (expected.Space == 2 && destination.Item.Space == 7)) ||
                expected.ItemKey != destination.Item.ItemKey ||
                expected.CreatureUid != 0 ||
                (expected.Space == 7 && expected.SlotIndex > 237) ||
                (destination.Item.Space == 7 && destination.End > 237) ||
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
            if (!destination.Stackable)
            {
                if (expected.ItemCount != amount)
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

                    if (destination.Item.SlotIndex >= destination.Begin &&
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
