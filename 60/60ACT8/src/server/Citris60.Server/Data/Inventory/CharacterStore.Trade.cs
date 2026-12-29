using SQLitePCL;

namespace Citris60.Server;

public sealed partial class AccountTrade
{
    /// <summary>
    /// 发放新物品时禁止复用的主背包槽位（如黑钻售货机硬币扣完为 0 时避开原硬币槽）。
    /// </summary>
    public int AvoidMainBagSlot { get; set; } = -1;
}

public sealed partial class CharacterStore
{
    // ---------------- data/character_trade.cpp ----------------

    /// <summary>
    /// 原子扣减角色金币并返回剩余金币余额（用于地下城丢弃金币、城镇销毁金币及召唤师桑德尔扣费）。
    /// </summary>
    public bool DeductCharacterGold(long characterId, uint amount, out uint remainingGold)
    {
        remainingGold = 0;
        if (characterId <= 0 || amount == 0 || amount > int.MaxValue)
            return false;

        lock (_mutex)
        {
            if (_db is null)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            uint balance;
            using (var update = Prepare(
                "UPDATE characters SET gold=gold-?1,updated_at=CURRENT_TIMESTAMP " +
                "WHERE character_id=?2 AND gold>=?1 RETURNING gold;"))
            {
                if (!update.IsValid)
                    return false;

                update.BindInt64(1, amount);
                update.BindInt64(2, characterId);
                if (!update.StepRow())
                    return false;

                balance = update.ColUInt(0);
                if (!update.StepDone())
                    return false;
            }

            if (!tx.Commit())
                return false;

            remainingGold = balance;
            return true;
        }
    }

    /// <summary>
    /// 镶嵌装扮徽章：原子扣除徽章材料并更新装扮孔位数据（对应 character_trade.cpp InlayAvatarEmblems）。
    /// </summary>
    public bool InlayAvatarEmblems(
        long accountId,
        long characterId,
        CharacterItem avatar,
        IReadOnlyList<CharacterItem> emblems,
        IReadOnlyList<uint> amounts,
        ReadOnlySpan<byte> sockets)
    {
        lock (_mutex)
        {
            if (_db is null ||
                avatar is null ||
                emblems is null ||
                amounts is null ||
                sockets.Length != 30 ||
                accountId <= 0 ||
                characterId <= 0 ||
                avatar.Space != 1 ||
                emblems.Count == 0 ||
                emblems.Count != amounts.Count ||
                NormalizeAvatarSockets(avatar.AvatarSockets).SequenceEqual(sockets))
            {
                return false;
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            var owner = new AccountTrade { AccountId = accountId };
            var delivered = new List<CharacterItem>();
            var consumed = new List<CharacterItem>();

            if (TradeItemsLocked(characterId, emblems, amounts, [], 0, 0, [], delivered, consumed, out _, owner, transaction: false) != StoreItemResult.Ok)
                return false;

            using (var update = Prepare(
                "UPDATE character_items SET avatar_sockets=?1 WHERE character_id=?2 " +
                "AND item_space=1 AND slot_index=?3 AND item_key=?4 AND avatar_sockets=?5 " +
                "AND (expires_at=0 OR expires_at>CAST(strftime('%s','now') AS INTEGER)) AND NOT EXISTS(SELECT 1 FROM character_item_locks l " +
                "WHERE l.character_id=?2 AND l.item_space=1 AND l.slot_index=?3 AND (l.unlock_at=0 OR l.unlock_at>CAST(strftime('%s','now') AS INTEGER)));"))
            {
                if (!update.IsValid)
                    return false;

                update.BindBlob(1, sockets);
                update.BindInt64(2, characterId);
                update.BindInt64(3, avatar.SlotIndex);
                update.BindInt64(4, avatar.ItemKey);
                update.BindBlob(5, NormalizeAvatarSockets(avatar.AvatarSockets));

                if (!update.StepDone() || Changes() != 1)
                    return false;
            }

            return tx.Commit();
        }
    }

    /// <summary>
    /// 使用装扮打孔器开启徽章孔位（对应 character_trade.cpp AddAvatarSockets）。
    /// </summary>
    public bool AddAvatarSockets(
        long accountId,
        long characterId,
        CharacterItem avatar,
        CharacterItem tool,
        ReadOnlySpan<byte> sockets)
    {
        lock (_mutex)
        {
            if (_db is null ||
                avatar is null ||
                tool is null ||
                sockets.Length != 30 ||
                accountId <= 0 ||
                characterId <= 0 ||
                avatar.Space != 1 ||
                tool.Space != 0 ||
                !NormalizeAvatarSockets(avatar.AvatarSockets).SequenceEqual(EmptyAvatarSockets) ||
                sockets.SequenceEqual(EmptyAvatarSockets))
            {
                return false;
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            var owner = new AccountTrade { AccountId = accountId };
            var delivered = new List<CharacterItem>();
            var consumed = new List<CharacterItem>();

            if (TradeItemsLocked(characterId, [tool], [1u], [], 0, 0, [], delivered, consumed, out _, owner, transaction: false) != StoreItemResult.Ok)
                return false;

            using (var update = Prepare(
                "UPDATE character_items SET avatar_sockets=?1 WHERE character_id=?2 " +
                "AND item_space=1 AND slot_index=?3 AND item_key=?4 AND avatar_sockets=?5 " +
                "AND (expires_at=0 OR expires_at>CAST(strftime('%s','now') AS INTEGER)) AND NOT EXISTS(SELECT 1 FROM character_item_locks l " +
                "WHERE l.character_id=?2 AND l.item_space=1 AND l.slot_index=?3 AND (l.unlock_at=0 OR l.unlock_at>CAST(strftime('%s','now') AS INTEGER)));"))
            {
                if (!update.IsValid)
                    return false;

                update.BindBlob(1, sockets);
                update.BindInt64(2, characterId);
                update.BindInt64(3, avatar.SlotIndex);
                update.BindInt64(4, avatar.ItemKey);
                update.BindBlob(5, EmptyAvatarSockets);

                if (!update.StepDone() || Changes() != 1)
                    return false;
            }

            return tx.Commit();
        }
    }

    /// <summary>
    /// 移除或扣减背包指定槽位物品（对应 character_trade.cpp RemoveBagItems）。
    /// </summary>
    public bool RemoveBagItems(long characterId, IReadOnlyList<CharacterItem> expected, IReadOnlyList<uint> amounts)
    {
        if (expected is null || expected.Count == 0)
            return false;

        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();
        return TradeItems(characterId, expected, amounts, [], 0, 0, [], delivered, consumed, out _) == StoreItemResult.Ok;
    }

    /// <summary>
    /// 统一商业与物品流转原子事务总入口（对应 character_trade.cpp TradeItems）。
    /// </summary>
    public StoreItemResult TradeItems(
        long characterId,
        IReadOnlyList<CharacterItem> expected,
        IReadOnlyList<uint> amounts,
        IReadOnlyList<EntryItemCost> materials,
        uint goldCost,
        uint goldCredit,
        IReadOnlyList<QuestItemGrant> grants,
        List<CharacterItem> delivered,
        List<CharacterItem> consumed,
        out uint balance,
        AccountTrade? accountTrade = null)
    {
        lock (_mutex)
        {
            return TradeItemsLocked(
                characterId, expected, amounts, materials, goldCost, goldCredit,
                grants, delivered, consumed, out balance, accountTrade, transaction: true);
        }
    }

    /// <summary>
    /// 已持锁状态下的商业、点券商城、拍卖行、邮件、高塔结算、NPC 好感与副职业统一原子事务内核（对应 character_trade.cpp TradeItemsLocked）。
    /// </summary>
    internal StoreItemResult TradeItemsLocked(
        long characterId,
        IReadOnlyList<CharacterItem> expected,
        IReadOnlyList<uint> amounts,
        IReadOnlyList<EntryItemCost> materials,
        uint goldCost,
        uint goldCredit,
        IReadOnlyList<QuestItemGrant> grants,
        List<CharacterItem> delivered,
        List<CharacterItem> consumed,
        out uint balance,
        AccountTrade? accountTrade,
        bool transaction)
    {
        balance = 0;
        if (accountTrade is not null)
        {
            accountTrade.FundsFailure = TradeFundsFailure.None;
            accountTrade.TutorialAlreadyCompleted = false;
        }

        if (_db is null)
            return StoreItemResult.DatabaseError;

        if (expected is null || amounts is null || materials is null || grants is null ||
            delivered is null || consumed is null ||
            characterId <= 0 || expected.Count > 100 || expected.Count != amounts.Count ||
            materials.Count > 100 || grants.Count > 100 || goldCost > int.MaxValue || goldCredit > int.MaxValue)
        {
            return StoreItemResult.Invalid;
        }

        if (accountTrade is not null &&
            (accountTrade.AccountId <= 0 ||
             accountTrade.CeraCost > int.MaxValue ||
             accountTrade.CeraCredit > 2_000_000_000u ||
             accountTrade.WinPointsCost > int.MaxValue ||
             accountTrade.RevivalCredit > int.MaxValue))
        {
            return StoreItemResult.Invalid;
        }

        if (accountTrade is not null && (accountTrade.TutorialModule < -1 || accountTrade.TutorialModule >= 66))
            return StoreItemResult.Invalid;

        if (accountTrade is not null && accountTrade.TutorialModule >= 0 &&
            (accountTrade.Expert is not null || accountTrade.Mail is not null || accountTrade.CashGift is not null || accountTrade.Auction is not null ||
             accountTrade.TowerReward is not null || accountTrade.NpcGift is not null ||
             accountTrade.CeraCost != 0 || accountTrade.CeraCredit != 0 || accountTrade.WinPointsCost != 0 || accountTrade.RevivalCredit != 0 || accountTrade.Premium.Kind != 0 ||
             accountTrade.CargoIncrease != 0 || accountTrade.CargoTargetCapacity != 0 ||
             accountTrade.ConsumeGmEffect != 0 || accountTrade.LimitGroup != 0 ||
             goldCost != 0 || expected.Count > 0 || materials.Count > 0))
        {
            return StoreItemResult.Invalid;
        }

        if (accountTrade?.CashGift is { } cashGift)
        {
            if (cashGift.Items.Count == 0 || cashGift.Items.Count > 36 ||
                expected.Count > 0 || materials.Count > 0 || grants.Count > 0 ||
                goldCost != 0 || goldCredit != 0 ||
                accountTrade.Expert is not null || accountTrade.Mail is not null || accountTrade.Auction is not null ||
                accountTrade.TowerReward is not null || accountTrade.NpcGift is not null ||
                accountTrade.CeraCredit != 0 || accountTrade.WinPointsCost != 0 || accountTrade.RevivalCredit != 0 || accountTrade.Premium.Kind != 0 || accountTrade.RewardPremiums.Count > 0 ||
                accountTrade.CargoIncrease != 0 || accountTrade.CargoTargetCapacity != 0 ||
                accountTrade.UnlockSkillStyle || accountTrade.CommitLetheSkillDecision || accountTrade.ConsumeGmEffect != 0)
            {
                return StoreItemResult.Invalid;
            }
        }

        if (accountTrade?.Expert is { } expert)
        {
            bool invalidDisjoint = expert.Disjoint &&
                (expert.Job != 3 || expert.Learn || expert.Enchant || materials.Count > 0 ||
                 expected.Count != 1 || amounts[0] != expected[0].ItemCount ||
                 grants.Count == 0 || expert.CapacityGrants.Count > 0);

            bool invalidRecipe = !expert.Disjoint &&
                (expert.Learn
                    ? (materials.Count > 0 || grants.Count > 0 || expert.CapacityGrants.Count > 0 ||
                       expected.Count != 1 || amounts[0] != 1 || expected[0].ItemKey != expert.Recipe)
                    : (expected.Count > 0 ||
                       (expert.Enchant
                           ? (grants.Count > 0 || expert.CapacityGrants.Count > 0 || materials.Count == 0)
                           : expert.CapacityGrants.Count == 0)));

            if (accountTrade.Mail is not null || accountTrade.Auction is not null ||
                accountTrade.TowerReward is not null || accountTrade.NpcGift is not null ||
                accountTrade.CeraCost != 0 || accountTrade.CeraCredit != 0 || accountTrade.RevivalCredit != 0 || accountTrade.Premium.Kind != 0 ||
                accountTrade.CargoIncrease != 0 || accountTrade.CargoTargetCapacity != 0 ||
                accountTrade.CommitLetheSkillDecision || accountTrade.ConsumeGmEffect != 0 || accountTrade.LimitGroup != 0 ||
                goldCost != 0 || goldCredit != 0 || expert.CapacityGrants.Count > 100 ||
                invalidDisjoint || invalidRecipe || (expert.Enchant && (expert.Learn || expert.Job != 1)))
            {
                return StoreItemResult.Invalid;
            }

            foreach (QuestItemGrant grant in expert.CapacityGrants)
            {
                if (grant.Item.ItemKey == 0 || grant.Item.ItemCount == 0 || grant.Item.ItemCount > int.MaxValue ||
                    grant.StackLimit == 0 || grant.StackLimit > int.MaxValue ||
                    (!grant.Stackable && grant.Item.ItemCount != 1))
                {
                    return StoreItemResult.Invalid;
                }
            }
        }

        if (accountTrade?.Mail is { } playerMail)
        {
            if (expected.Count > 10 || materials.Count > 0 || grants.Count > 0 || goldCredit != 0 ||
                accountTrade.Auction is not null || accountTrade.TowerReward is not null || accountTrade.NpcGift is not null ||
                accountTrade.CeraCost != 0 || accountTrade.RevivalCredit != 0 || accountTrade.Premium.Kind != 0 ||
                accountTrade.CargoIncrease != 0 || accountTrade.CargoTargetCapacity != 0 ||
                accountTrade.CommitLetheSkillDecision || accountTrade.ConsumeGmEffect != 0 || accountTrade.LimitGroup != 0 ||
                (ulong)playerMail.Gold + playerMail.Postage != goldCost)
            {
                return StoreItemResult.Invalid;
            }
        }

        if (accountTrade?.Auction is { } auction)
        {
            if (auction.Listing.Seller != characterId || materials.Count > 0 || grants.Count > 0 || goldCredit != 0 ||
                accountTrade.CeraCost != 0 || accountTrade.RevivalCredit != 0 || accountTrade.Premium.Kind != 0 ||
                accountTrade.NpcGift is not null || accountTrade.CargoIncrease != 0 || accountTrade.CargoTargetCapacity != 0 ||
                accountTrade.ConsumeGmEffect != 0 || accountTrade.LimitGroup != 0 || accountTrade.TowerReward is not null)
            {
                return StoreItemResult.Invalid;
            }

            if (auction.Cancel)
            {
                if (expected.Count > 0 || goldCost != 0)
                    return StoreItemResult.Invalid;
            }
            else
            {
                // s269：活动 57 可把上架押金改到非 10,000（如 5,000）；此处与挂单记录的实际押金比对，不再写死 10,000。
                if (expected.Count != 1 || goldCost != auction.Listing.DepositGold)
                    return StoreItemResult.Invalid;

                CharacterItem source = expected[0];
                CharacterItem held = auction.Listing.Item;
                if (amounts[0] != held.ItemCount || source.Space != held.Space || source.SlotIndex != held.SlotIndex ||
                    source.ItemKey != held.ItemKey || source.Durability != held.Durability || source.ItemAttr != held.ItemAttr ||
                    source.Sealed != held.Sealed || source.EnhanceType != held.EnhanceType || source.EnhanceValue != held.EnhanceValue ||
                    source.ExpiresAt != held.ExpiresAt || source.CreatureUid != held.CreatureUid ||
                    source.QualitySeed != held.QualitySeed ||
                    !NormalizeAvatarSockets(source.AvatarSockets).SequenceEqual(NormalizeAvatarSockets(held.AvatarSockets)))
                {
                    return StoreItemResult.Invalid;
                }
            }
        }

        var slots = new HashSet<uint>();
        for (int i = 0; i < expected.Count; i++)
        {
            CharacterItem item = expected[i];
            if (item is null)
                return StoreItemResult.Invalid;

            bool container =
                (item.Space == 0 && item.SlotIndex is >= 3 and <= 231) ||
                (item.Space == 1 && item.SlotIndex <= 104 && item.ItemCount == 1) ||
                (item.Space == 7 && item.SlotIndex is >= 140 and <= 188 && item.ItemCount == 1 && item.CreatureUid == 0);

            if (!container || item.ItemKey == 0 || amounts[i] == 0 || amounts[i] > item.ItemCount ||
                !slots.Add(((uint)item.Space << 16) | item.SlotIndex))
            {
                return StoreItemResult.Invalid;
            }
        }

        foreach (EntryItemCost material in materials)
        {
            if (material.Item == 0 || material.Count == 0 || material.Count > int.MaxValue || !material.Consume)
                return StoreItemResult.Invalid;
        }

        foreach (QuestItemGrant grant in grants)
        {
            if (grant is null || grant.Item.ItemKey == 0 || grant.Item.ItemCount == 0 || grant.Item.ItemCount > int.MaxValue ||
                grant.StackLimit == 0 || grant.StackLimit > int.MaxValue ||
                (!grant.Stackable && grant.Item.ItemCount != 1))
            {
                return StoreItemResult.Invalid;
            }
        }

        using var tx = BeginWrite(transaction);
        if (!tx.Ok)
            return StoreItemResult.DatabaseError;

        uint ceraBalance = 0;
        uint winPointsBalance = 0;
        uint revivalBalance = 0;

        if (accountTrade is not null)
        {
            uint startingGold;
            using (var funds = Prepare(
                "SELECT a.cera,c.gold,c.win_points FROM accounts a JOIN characters c ON c.account_id=a.account_id " +
                "WHERE a.account_id=?1 AND c.character_id=?2 AND (?3=0 OR a.gm_enabled=1);"))
            {
                if (!funds.IsValid)
                    return StoreItemResult.DatabaseError;

                funds.BindInt64(1, accountTrade.AccountId);
                funds.BindInt64(2, characterId);
                funds.BindInt(3, accountTrade.RequireGm ? 1 : 0);
                if (!funds.StepRow())
                    return StoreItemResult.Invalid;

                if (funds.ColInt64(0) < accountTrade.CeraCost)
                {
                    accountTrade.FundsFailure = TradeFundsFailure.Cera;
                    return StoreItemResult.Invalid;
                }
                if (funds.ColInt64(1) < goldCost)
                {
                    accountTrade.FundsFailure = TradeFundsFailure.Gold;
                    return StoreItemResult.Invalid;
                }
                if (funds.ColInt64(2) < accountTrade.WinPointsCost)
                {
                    accountTrade.FundsFailure = TradeFundsFailure.WinPoints;
                    return StoreItemResult.Invalid;
                }

                startingGold = funds.ColUInt(1);
            }

            if (accountTrade.UnlockSkillStyle)
            {
                // 双天赋开启与扣款同属一笔事务，防止重复扣费
                using var unlock = Prepare(
                    "UPDATE characters SET skill_style=0 WHERE character_id=?1 AND account_id=?2 AND skill_style=-1;");
                if (!unlock.IsValid)
                    return StoreItemResult.DatabaseError;
                unlock.BindInt64(1, characterId);
                unlock.BindInt64(2, accountTrade.AccountId);
                if (!unlock.StepDone())
                    return StoreItemResult.DatabaseError;
                if (Changes() != 1)
                    return StoreItemResult.Invalid;
            }

            if (accountTrade.CommitLetheSkillDecision)
            {
                long decisionNow = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (!CommitLetheSkillDecisionLocked(accountTrade.AccountId, decisionNow))
                    return StoreItemResult.Invalid;
            }

            if (accountTrade.TutorialModule >= 0)
            {
                if (!CompleteModuleLocked(characterId, (byte)accountTrade.TutorialModule, out bool inserted))
                    return StoreItemResult.DatabaseError;

                if (!inserted)
                {
                    if (!tx.Commit())
                        return StoreItemResult.DatabaseError;
                    accountTrade.TutorialAlreadyCompleted = true;
                    delivered.Clear();
                    consumed.Clear();
                    balance = startingGold;
                    return StoreItemResult.Ok;
                }
            }

            if (accountTrade.LimitGroup != 0)
            {
                using var reserve = Prepare(
                    "INSERT OR IGNORE INTO account_cash_purchase_limits(account_id,limit_group) VALUES(?1,?2);");
                if (!reserve.IsValid)
                    return StoreItemResult.DatabaseError;
                reserve.BindInt64(1, accountTrade.AccountId);
                reserve.BindInt64(2, accountTrade.LimitGroup);
                if (!reserve.StepDone())
                    return StoreItemResult.DatabaseError;
                if (Changes() != 1)
                    return StoreItemResult.Invalid;
            }

            using (var debit = Prepare(
                "UPDATE accounts SET cera=cera-?2 WHERE account_id=?1 " +
                "AND cera BETWEEN ?2 AND 2147483647 AND EXISTS(SELECT 1 FROM characters " +
                "WHERE character_id=?3 AND account_id=?1);"))
            {
                if (!debit.IsValid)
                    return StoreItemResult.DatabaseError;
                debit.BindInt64(1, accountTrade.AccountId);
                debit.BindInt64(2, accountTrade.CeraCost);
                debit.BindInt64(3, characterId);
                if (!debit.StepDone())
                    return StoreItemResult.DatabaseError;
                if (Changes() != 1)
                    return StoreItemResult.Invalid;
            }

            if (accountTrade.CeraCredit > 0)
            {
                using var creditCera = Prepare(
                    "UPDATE accounts SET cera=MIN(2000000000,cera+?2) WHERE account_id=?1 " +
                    "AND EXISTS(SELECT 1 FROM characters WHERE character_id=?3 AND account_id=?1);");
                if (!creditCera.IsValid)
                    return StoreItemResult.DatabaseError;
                creditCera.BindInt64(1, accountTrade.AccountId);
                creditCera.BindInt64(2, accountTrade.CeraCredit);
                creditCera.BindInt64(3, characterId);
                if (!creditCera.StepDone() || Changes() != 1)
                    return StoreItemResult.Invalid;
            }

            using (var coins = Prepare(
                "UPDATE characters SET revival_coins=revival_coins+?3 " +
                "WHERE character_id=?1 AND account_id=?2 AND revival_coins BETWEEN 0 AND 2147483647-?3 " +
                "AND (?4=0 OR revival_coins=0);"))
            {
                if (!coins.IsValid)
                    return StoreItemResult.DatabaseError;
                coins.BindInt64(1, characterId);
                coins.BindInt64(2, accountTrade.AccountId);
                coins.BindInt64(3, accountTrade.RevivalCredit);
                coins.BindInt(4, accountTrade.RequireEmptyRevival ? 1 : 0);
                if (!coins.StepDone())
                    return StoreItemResult.DatabaseError;
                if (Changes() != 1)
                    return StoreItemResult.Invalid;
            }

            if (accountTrade.WinPointsCost > 0)
            {
                using var debitWinPoints = Prepare(
                    "UPDATE characters SET win_points=win_points-?3 " +
                    "WHERE character_id=?1 AND account_id=?2 AND win_points BETWEEN ?3 AND 2147483647;");
                if (!debitWinPoints.IsValid)
                    return StoreItemResult.DatabaseError;
                debitWinPoints.BindInt64(1, characterId);
                debitWinPoints.BindInt64(2, accountTrade.AccountId);
                debitWinPoints.BindInt64(3, accountTrade.WinPointsCost);
                if (!debitWinPoints.StepDone())
                    return StoreItemResult.DatabaseError;
                if (Changes() != 1)
                {
                    accountTrade.FundsFailure = TradeFundsFailure.WinPoints;
                    return StoreItemResult.Invalid;
                }
            }

            using (var balances = Prepare(
                "SELECT a.cera,c.revival_coins,c.win_points FROM accounts a JOIN characters c " +
                "ON c.account_id=a.account_id WHERE a.account_id=?1 AND c.character_id=?2;"))
            {
                if (!balances.IsValid)
                    return StoreItemResult.DatabaseError;
                balances.BindInt64(1, accountTrade.AccountId);
                balances.BindInt64(2, characterId);
                if (!balances.StepRow())
                    return StoreItemResult.DatabaseError;
                ceraBalance = balances.ColUInt(0);
                revivalBalance = balances.ColUInt(1);
                winPointsBalance = balances.ColUInt(2);
            }
        }

        if (accountTrade is not null && accountTrade.Premium.Kind != 0)
        {
            long premNow = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!ExtendPremiumLocked(accountTrade.AccountId, accountTrade.Premium, premNow))
                return StoreItemResult.Invalid;

            if (accountTrade.Premium.Kind == (ushort)PremiumKind.Lethe)
            {
                if (!CaptureLetheSnapshotIfMissingLocked(accountTrade.AccountId, characterId, premNow, out bool snapCreated))
                    return StoreItemResult.DatabaseError;
                if (snapCreated)
                    accountTrade.LetheSnapshotCreated = true;
            }
        }

        if (accountTrade is not null)
        {
            if (accountTrade.RewardPremiums.Count > 100)
                return StoreItemResult.Invalid;

            long rewardNow = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (PremiumPurchase premium in accountTrade.RewardPremiums)
            {
                if (!ExtendPremiumLocked(accountTrade.AccountId, premium, rewardNow))
                    return StoreItemResult.Invalid;

                if (premium.Kind == (ushort)PremiumKind.Lethe)
                {
                    if (!CaptureLetheSnapshotIfMissingLocked(accountTrade.AccountId, characterId, rewardNow, out bool snapCreated))
                        return StoreItemResult.DatabaseError;
                    if (snapCreated)
                        accountTrade.LetheSnapshotCreated = true;
                }
            }
        }

        if (accountTrade?.NpcGift is not null && !CommitNpcGiftLocked(characterId, accountTrade.NpcGift))
            return StoreItemResult.Invalid;

        if (accountTrade?.Auction is not null && !CommitAuctionLocked(characterId, accountTrade.Auction))
            return StoreItemResult.Invalid;

        if (accountTrade is not null && accountTrade.ConsumeGmEffect != 0)
        {
            if (!accountTrade.RequireGm || accountTrade.ConsumeGmEffect > 3)
                return StoreItemResult.Invalid;

            using var consume = Prepare(
                "UPDATE character_gm_effects SET pending=0 WHERE character_id=?1 AND effect=?2 AND pending=1;");
            if (!consume.IsValid)
                return StoreItemResult.DatabaseError;
            consume.BindInt64(1, characterId);
            consume.BindInt(2, accountTrade.ConsumeGmEffect);
            if (!consume.StepDone() || Changes() != 1)
                return StoreItemResult.Invalid;
        }

        if (accountTrade is not null && accountTrade.CargoIncrease != 0)
        {
            if (accountTrade.CargoIncrease != 16 || accountTrade.CargoRequiredCapacity == 0)
                return StoreItemResult.Invalid;

            using var upgrade = Prepare(
                "UPDATE characters SET cargo_capacity=cargo_capacity+16 " +
                "WHERE account_id=?1 AND cargo_capacity=?2 AND character_id=?3 AND cargo_capacity IN (8,24,40,56,72,88,104) RETURNING cargo_capacity;");
            if (!upgrade.IsValid)
                return StoreItemResult.DatabaseError;
            upgrade.BindInt64(1, accountTrade.AccountId);
            upgrade.BindInt(2, accountTrade.CargoRequiredCapacity);
            upgrade.BindInt64(3, characterId);
            if (!upgrade.StepRow())
                return StoreItemResult.Invalid;
            accountTrade.CargoCapacity = upgrade.ColUShort(0);
            if (!upgrade.StepDone())
                return StoreItemResult.DatabaseError;
        }

        if (accountTrade is not null && accountTrade.CargoTargetCapacity != 0)
        {
            ushort target = accountTrade.CargoTargetCapacity;
            if (target < 24 || target > 120 || ((target - 8) % 16) != 0 || accountTrade.CargoIncrease != 0)
                return StoreItemResult.Invalid;

            using var upgrade = Prepare(
                "UPDATE characters SET cargo_capacity=MAX(cargo_capacity,?2) " +
                "WHERE account_id=?1 AND character_id=?3 AND cargo_capacity IN (8,24,40,56,72,88,104,120) RETURNING cargo_capacity;");
            if (!upgrade.IsValid)
                return StoreItemResult.DatabaseError;
            upgrade.BindInt64(1, accountTrade.AccountId);
            upgrade.BindInt(2, target);
            upgrade.BindInt64(3, characterId);
            if (!upgrade.StepRow())
                return StoreItemResult.Invalid;
            accountTrade.CargoCapacity = upgrade.ColUShort(0);
            if (!upgrade.StepDone())
                return StoreItemResult.DatabaseError;
        }

        using (var money = Prepare(
            "UPDATE characters SET gold=gold-?2+?3,updated_at=CURRENT_TIMESTAMP " +
            "WHERE character_id=?1 AND gold BETWEEN ?2 AND 2147483647 AND gold-?2+?3<=2147483647;"))
        {
            if (!money.IsValid)
                return StoreItemResult.DatabaseError;
            money.BindInt64(1, characterId);
            money.BindInt64(2, goldCost);
            money.BindInt64(3, goldCredit);
            if (!money.StepDone())
                return StoreItemResult.DatabaseError;
            if (Changes() != 1)
                return StoreItemResult.Invalid;
        }

        var removed = new List<CharacterItem>();
        var added = new List<CharacterItem>();

        for (int i = 0; i < expected.Count; i++)
        {
            CharacterItem item = expected[i];
            using var remove = Prepare(amounts[i] == item.ItemCount
                ? "DELETE FROM character_items WHERE character_id=?1 AND item_space=?11 AND slot_index=?2 " +
                  "AND item_key=?3 AND item_count=?4 AND durability=?5 AND enhance_type=?6 AND enhance_value=?7 AND sealed=?9 AND item_attr=?10 AND expires_at=?12 AND enchant_card=?13 AND creature_uid=?14 AND quality_seed=?15 AND avatar_sockets=?16 AND (expires_at=0 OR expires_at>CAST(strftime('%s','now') AS INTEGER));"
                : "UPDATE character_items SET item_count=item_count-?8 WHERE character_id=?1 AND item_space=?11 AND slot_index=?2 " +
                  "AND item_key=?3 AND item_count=?4 AND durability=?5 AND enhance_type=?6 AND enhance_value=?7 AND sealed=?9 AND item_attr=?10 AND expires_at=?12 AND enchant_card=?13 AND creature_uid=?14 AND quality_seed=?15 AND avatar_sockets=?16 AND (expires_at=0 OR expires_at>CAST(strftime('%s','now') AS INTEGER));");
            if (!remove.IsValid)
                return StoreItemResult.DatabaseError;

            remove.BindInt64(1, characterId);
            remove.BindInt64(2, item.SlotIndex);
            remove.BindInt64(3, item.ItemKey);
            remove.BindInt64(4, item.ItemCount);
            remove.BindInt64(5, item.Durability);
            remove.BindInt64(6, item.EnhanceType);
            remove.BindInt64(7, item.EnhanceValue);
            remove.BindInt(9, item.Sealed ? 1 : 0);
            remove.BindInt(10, item.ItemAttr);
            remove.BindInt(11, item.Space);
            remove.BindInt64(12, item.ExpiresAt);
            remove.BindInt64(13, item.EnchantCard);
            remove.BindInt64(14, item.CreatureUid);
            remove.BindInt64(15, item.QualitySeed);
            remove.BindBlob(16, NormalizeAvatarSockets(item.AvatarSockets));
            if (amounts[i] != item.ItemCount)
                remove.BindInt64(8, amounts[i]);

            if (!remove.StepDone())
                return StoreItemResult.DatabaseError;
            if (Changes() != 1)
                return StoreItemResult.Invalid;

            CharacterItem taken = item.Clone();
            taken.ItemCount = amounts[i];
            removed.Add(taken);
        }

        foreach (EntryItemCost material in materials)
        {
            var stacks = new List<(uint Slot, uint Count)>();
            using (var query = Prepare(
                "SELECT slot_index,item_count FROM character_items WHERE character_id=?1 " +
                "AND item_space=0 AND item_key=?2 AND slot_index BETWEEN 3 AND 231 AND item_count>0 AND (expires_at=0 OR expires_at>CAST(strftime('%s','now') AS INTEGER)) ORDER BY slot_index;"))
            {
                if (!query.IsValid)
                    return StoreItemResult.DatabaseError;
                query.BindInt64(1, characterId);
                query.BindInt64(2, material.Item);

                int status;
                while ((status = query.Step()) == raw.SQLITE_ROW)
                {
                    long count = query.ColInt64(1);
                    if (count <= 0 || count > int.MaxValue)
                        return StoreItemResult.Invalid;
                    stacks.Add(((uint)query.ColInt(0), (uint)count));
                }

                if (status != raw.SQLITE_DONE)
                    return StoreItemResult.DatabaseError;
            }

            uint remaining = material.Count;
            foreach (var (stackSlot, stackCount) in stacks)
            {
                if (remaining == 0)
                    break;

                uint take = Math.Min(remaining, stackCount);
                using var remove = Prepare(take == stackCount
                    ? "DELETE FROM character_items WHERE character_id=?1 AND item_space=0 AND slot_index=?2 AND item_key=?3 AND item_count=?4;"
                    : "UPDATE character_items SET item_count=item_count-?5 WHERE character_id=?1 AND item_space=0 AND slot_index=?2 AND item_key=?3 AND item_count=?4;");
                if (!remove.IsValid)
                    return StoreItemResult.DatabaseError;

                remove.BindInt64(1, characterId);
                remove.BindInt64(2, stackSlot);
                remove.BindInt64(3, material.Item);
                remove.BindInt64(4, stackCount);
                if (take != stackCount)
                    remove.BindInt64(5, take);

                if (!remove.StepDone() || Changes() != 1)
                    return StoreItemResult.DatabaseError;

                removed.Add(new CharacterItem
                {
                    SlotIndex = stackSlot,
                    ItemKey = material.Item,
                    ItemCount = take,
                });
                remaining -= take;
            }

            if (remaining != 0)
            {
                if (accountTrade is not null)
                    accountTrade.MaterialShortage = true;
                return StoreItemResult.Invalid;
            }
        }

        if (accountTrade?.Expert is not null && removed.Count > byte.MaxValue)
            return StoreItemResult.Invalid;

        StoreItemResult StoreGrants(IReadOnlyList<QuestItemGrant> pending, List<CharacterItem> stored)
        {
            for (int grantIndex = 0; grantIndex < pending.Count; grantIndex++)
            {
                QuestItemGrant grant = pending[grantIndex];
                CharacterItem source = grant.Item.Clone();
                bool hasExpiryRule = _itemExpiryRules.TryGetValue(source.ItemKey, out ItemExpiryRule expiryRule);
                if (grant.Stackable && (hasExpiryRule || source.ExpiresAt != 0))
                {
                    uint normDur = source.Durability;
                    long normExp = source.ExpiresAt;
                    if (!ItemExpiryRules.NormalizeStackExpiry(
                            hasExpiryRule ? expiryRule : default,
                            DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                            ref normDur,
                            ref normExp))
                    {
                        return StoreItemResult.Invalid;
                    }
                    source.Durability = normDur;
                    source.ExpiresAt = normExp;
                }

                uint remaining = source.ItemCount;
                while (remaining != 0)
                {
                    if (stored.Count >= 254)
                        return StoreItemResult.Full;

                    CharacterItem item = source.Clone();
                    item.ItemCount = Math.Min(remaining, grant.StackLimit);

                    int avoidMainSlot = accountTrade?.AvoidMainBagSlot ?? -1;
                    if (grant.Stackable)
                    {
                        using var partial = Prepare(
                            "SELECT (?4 - item_count) FROM character_items WHERE character_id=?1 " +
                            "AND item_key=?2 AND item_space=?3 AND (slot_index BETWEEN ?5 AND ?6 OR slot_index BETWEEN ?12 AND ?13) " +
                            "AND item_count>0 AND item_count<?4 AND durability=?7 AND enhance_type=?8 AND enhance_value=?9 " +
                            "AND sealed=?10 AND item_attr=?11 AND expires_at=?14 AND enchant_card=?15 " +
                            "AND (?16<0 OR item_space<>0 OR slot_index<>?16) " +
                            "ORDER BY slot_index LIMIT 1;");
                        if (!partial.IsValid)
                            return StoreItemResult.DatabaseError;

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
                        partial.BindInt(16, avoidMainSlot);

                        int partialStatus = partial.Step();
                        if (partialStatus == raw.SQLITE_ROW)
                            item.ItemCount = Math.Min(item.ItemCount, partial.ColUInt(0));
                        else if (partialStatus != raw.SQLITE_DONE)
                            return StoreItemResult.DatabaseError;
                    }

                    StoreItemResult result = StoreItemLocked(
                        characterId, item, grant.Begin, grant.End, grant.Stackable,
                        grant.StackLimit, out uint storedSlot, grant.ExtraStackBegin, grant.ExtraStackEnd,
                        avoidSlot: avoidMainSlot);
                    item.SlotIndex = storedSlot;

                    if (result == StoreItemResult.Full && accountTrade is not null &&
                        (accountTrade.TowerReward is not null || accountTrade.TutorialModule >= 0))
                    {
                        bool tower = accountTrade.TowerReward is not null;
                        var mail = new MailAttachment
                        {
                            Item = item.Clone(),
                            Sender = tower ? "Tower" : "Tutorial",
                            Subject = tower ? "Tower clear reward" : "Tutorial reward",
                        };
                        string key = (tower
                            ? $"tower:{accountTrade.TowerReward!.Run}"
                            : $"tutorial:{accountTrade.TutorialModule}") + $":{grantIndex}:{remaining}";

                        if (!CreateSystemMailLocked(characterId, key, mail))
                            return StoreItemResult.DatabaseError;

                        remaining -= item.ItemCount;
                        continue;
                    }

                    if (result != StoreItemResult.Ok)
                    {
                        DnfLog.Warn("inventory", $"StoreGrants failed char={characterId} idx={grantIndex}/{pending.Count} key={item.ItemKey} space={item.Space} count={item.ItemCount} range={grant.Begin}-{grant.End} stackable={grant.Stackable} limit={grant.StackLimit} result={(int)result}");
                        return result;
                    }

                    stored.Add(item);
                    remaining -= item.ItemCount;
                }
            }

            return StoreItemResult.Ok;
        }

        if (accountTrade?.Expert is { CapacityGrants.Count: > 0 } expertCapacity)
        {
            using var capacitySp = Savepoint("expert_capacity");
            if (!capacitySp.Ok)
                return StoreItemResult.DatabaseError;

            var capacity = new List<CharacterItem>();
            StoreItemResult capResult = StoreGrants(expertCapacity.CapacityGrants, capacity);
            capacitySp.Rollback();
            if (capResult != StoreItemResult.Ok)
                return capResult;
        }

        StoreItemResult storedResult = StoreGrants(grants, added);
        if (storedResult != StoreItemResult.Ok)
            return storedResult;

        if (accountTrade?.Expert is { Disjoint: true } && added.Count > byte.MaxValue)
            return StoreItemResult.Invalid;

        uint updatedBalance;
        using (var readMoney = Prepare("SELECT gold FROM characters WHERE character_id=?1;"))
        {
            if (!readMoney.IsValid)
                return StoreItemResult.DatabaseError;
            readMoney.BindInt64(1, characterId);
            if (!readMoney.StepRow())
                return StoreItemResult.DatabaseError;
            updatedBalance = readMoney.ColUInt(0);
        }

        if (accountTrade?.TowerReward is not null && !CommitTowerRewardLocked(characterId, accountTrade.TowerReward))
            return StoreItemResult.DatabaseError;

        if (accountTrade?.Mail is not null && !CommitPlayerMailLocked(characterId, accountTrade.Mail, removed))
            return StoreItemResult.Invalid;

        if (accountTrade?.CashGift is not null && !CommitCashGiftLocked(characterId, accountTrade.CashGift))
            return StoreItemResult.Invalid;

        if (accountTrade?.Expert is not null && !CommitExpertTradeLocked(characterId, accountTrade.Expert))
            return StoreItemResult.Invalid;

        if (!tx.Commit())
            return StoreItemResult.DatabaseError;

        delivered.Clear();
        delivered.AddRange(added);
        consumed.Clear();
        consumed.AddRange(removed);
        balance = updatedBalance;

        if (accountTrade is not null)
        {
            accountTrade.CeraBalance = ceraBalance;
            accountTrade.WinPointsBalance = winPointsBalance;
            accountTrade.RevivalBalance = revivalBalance;
        }

        return StoreItemResult.Ok;
    }
}
