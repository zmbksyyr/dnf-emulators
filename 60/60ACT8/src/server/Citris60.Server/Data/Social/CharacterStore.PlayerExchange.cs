namespace Citris60.Server;

/// <summary>
/// 玩家面对面交易原子结算与角色创角时间戳查询（对应 data/player_exchange.cpp，保留事务内交易装备锁 character_item_locks 拦截）。
/// </summary>
public sealed partial class CharacterStore
{
    public bool CharacterCreatedAt(long account, long character, out uint timestamp)
    {
        timestamp = 0;
        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var query = Prepare(
                "SELECT CAST(strftime('%s',created_at) AS INTEGER) FROM characters WHERE account_id=?1 AND character_id=?2;");
            if (!query.IsValid)
                return false;

            query.BindInt64(1, account);
            query.BindInt64(2, character);
            if (!query.StepRow() || query.ColIsNull(0))
                return false;

            long value = query.ColInt64(0);
            if (value <= 0 || value > int.MaxValue)
                return false;

            timestamp = (uint)value;
            return true;
        }
    }

    public StoreItemResult ExchangePlayers(PlayerExchange exchange)
    {
        if (exchange?.Sides is null || exchange.Sides.Length != 2 || exchange.Sides[0] is null || exchange.Sides[1] is null)
            return StoreItemResult.Invalid;

        lock (_mutex)
        {
            if (_db is null)
                return StoreItemResult.DatabaseError;

            var pendingSides = new PlayerExchangeSide[2];
            for (int s = 0; s < 2; s++)
            {
                PlayerExchangeSide src = exchange.Sides[s];
                if (src.Expected is null || src.Amounts is null || src.Grants is null)
                    return StoreItemResult.Invalid;

                pendingSides[s] = new PlayerExchangeSide
                {
                    Account = src.Account,
                    Character = src.Character,
                    Gold = src.Gold,
                    GoldFeePercent = src.GoldFeePercent,
                    Balance = src.Balance,
                    Expected = src.Expected.Select(static x => x.Clone()).ToList(),
                    Amounts = [.. src.Amounts],
                    Grants = src.Grants.Select(static g => g.Clone()).ToList(),
                    Received = [],
                    Consumed = [],
                };
            }

            if (pendingSides[0].Character == pendingSides[1].Character)
                return StoreItemResult.Invalid;

            foreach (PlayerExchangeSide side in pendingSides)
            {
                if (side.Account <= 0 ||
                    side.Character <= 0 ||
                    side.Gold > int.MaxValue ||
                    side.GoldFeePercent is < 0 or > 100 ||
                    side.Expected.Count != side.Amounts.Count ||
                    side.Expected.Count != side.Grants.Count ||
                    side.Expected.Count > 24)
                {
                    return StoreItemResult.Invalid;
                }

                for (int i = 0; i < side.Expected.Count; i++)
                {
                    CharacterItem item = side.Expected[i];
                    CharacterItem grant = side.Grants[i].Item;
                    if (item is null ||
                        grant is null ||
                        grant.ItemKey != item.ItemKey ||
                        grant.ItemCount != side.Amounts[i] ||
                        grant.Space != item.Space ||
                        grant.Durability != item.Durability ||
                        grant.EnhanceType != item.EnhanceType ||
                        grant.EnhanceValue != item.EnhanceValue ||
                        grant.Sealed != item.Sealed ||
                        grant.ItemAttr != item.ItemAttr ||
                        grant.ExpiresAt != item.ExpiresAt ||
                        grant.EnchantCard != item.EnchantCard ||
                        grant.QualitySeed != item.QualitySeed ||
                        !AvatarSocketsEqual(grant.AvatarSockets, item.AvatarSockets) ||
                        item.CreatureUid != 0 ||
                        grant.CreatureUid != 0)
                    {
                        return StoreItemResult.Invalid;
                    }
                }
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return StoreItemResult.DatabaseError;

            using var lockCheck = Prepare(
                "SELECT 1 FROM character_item_locks " +
                "WHERE character_id=?1 AND item_space=?2 AND slot_index=?3 " +
                "AND (unlock_at=0 OR unlock_at>CAST(strftime('%s','now') AS INTEGER));");
            if (!lockCheck.IsValid)
                return StoreItemResult.DatabaseError;

            foreach (PlayerExchangeSide side in pendingSides)
            {
                using var owner = Prepare("SELECT 1 FROM characters WHERE account_id=?1 AND character_id=?2;");
                if (!owner.IsValid)
                    return StoreItemResult.DatabaseError;
                owner.BindInt64(1, side.Account);
                owner.BindInt64(2, side.Character);
                if (!owner.StepRow())
                    return StoreItemResult.Invalid;
                owner.Reset();

                // 事务内复核双方待交易物品是否存在装备锁（永久锁 unlock_at=0 或解锁倒计时未到期），严防锁定装备流转
                foreach (CharacterItem item in side.Expected)
                {
                    lockCheck.Reset();
                    lockCheck.BindInt64(1, side.Character);
                    lockCheck.BindInt(2, item.Space);
                    lockCheck.BindInt64(3, item.SlotIndex);
                    if (lockCheck.StepRow())
                        return StoreItemResult.Invalid;
                }

                var unused = new List<CharacterItem>();
                StoreItemResult removed = TradeItemsLocked(
                    side.Character, side.Expected, side.Amounts, [],
                    side.Gold, 0, [], unused, side.Consumed, out uint afterDebitBalance, null, false);
                if (removed != StoreItemResult.Ok)
                    return removed;
                side.Balance = afterDebitBalance;
            }

            for (int i = 0; i < pendingSides.Length; i++)
            {
                PlayerExchangeSide recipient = pendingSides[i];
                PlayerExchangeSide sender = pendingSides[1 - i];
                // s258：活动 29 —— 玩家间交易收款方按自身有效黑名单层数缴纳金币手续费（系统回收，付款方仍全额扣除）
                uint receivedGold = sender.Gold;
                if (receivedGold > 0 && recipient.GoldFeePercent > 0)
                    receivedGold -= (uint)((ulong)receivedGold * (uint)recipient.GoldFeePercent / 100UL);
                var unused = new List<CharacterItem>();
                StoreItemResult received = TradeItemsLocked(
                    recipient.Character, [], [], [],
                    0, receivedGold, sender.Grants, recipient.Received, unused, out uint finalBalance, null, false);
                if (received != StoreItemResult.Ok)
                    return received;
                recipient.Balance = finalBalance;
            }

            if (!tx.Commit())
                return StoreItemResult.DatabaseError;

            for (int s = 0; s < 2; s++)
            {
                PlayerExchangeSide dst = exchange.Sides[s];
                PlayerExchangeSide committed = pendingSides[s];
                dst.Balance = committed.Balance;
                dst.Received.Clear();
                dst.Received.AddRange(committed.Received);
                dst.Consumed.Clear();
                dst.Consumed.AddRange(committed.Consumed);
            }

            return StoreItemResult.Ok;
        }
    }
}
