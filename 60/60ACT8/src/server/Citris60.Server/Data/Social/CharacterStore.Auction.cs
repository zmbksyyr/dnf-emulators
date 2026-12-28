using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// 拍卖行托管挂单、均价查询、竞拍一口价与到期结算持久化（对应 data/auction_store.cpp、data/auction_queries.cpp、data/auction_settlement.cpp）。
/// </summary>
public sealed partial class CharacterStore
{
    internal bool EnsureAuctionSchemaLocked()
    {
        if (_schemasReady)
            return _db is not null;

        if (_db is null ||
            !Exec("CREATE TABLE IF NOT EXISTS auction_escrow(" +
                  "id INTEGER PRIMARY KEY AUTOINCREMENT,seller INTEGER NOT NULL,created_at INTEGER NOT NULL," +
                  "closed INTEGER NOT NULL DEFAULT 0 CHECK(closed IN(0,1))," +
                  "space INTEGER NOT NULL,slot INTEGER NOT NULL,item INTEGER NOT NULL,count INTEGER NOT NULL CHECK(count>0)," +
                  "durability INTEGER NOT NULL,enhance_type INTEGER NOT NULL,enhance_value INTEGER NOT NULL," +
                  "sealed INTEGER NOT NULL,attr INTEGER NOT NULL,expires_at INTEGER NOT NULL,creature_uid INTEGER NOT NULL," +
                  "bid INTEGER NOT NULL CHECK(bid>0),buyout INTEGER NOT NULL CHECK(buyout>=bid)," +
                  "deposit INTEGER NOT NULL DEFAULT 10000 CHECK(deposit BETWEEN 0 AND 2000000000)," +
                  "FOREIGN KEY(seller) REFERENCES characters(character_id));"))
        {
            return false;
        }

        if (!HasColumn("auction_escrow", "avatar_sockets") &&
            !Exec("ALTER TABLE auction_escrow ADD COLUMN avatar_sockets BLOB NOT NULL DEFAULT X'000000000000000000000000000000000000000000000000000000000000' CHECK(length(avatar_sockets)=30);"))
            return false;

        if (!HasColumn("auction_escrow", "quality_seed") &&
            !Exec("ALTER TABLE auction_escrow ADD COLUMN quality_seed INTEGER NOT NULL DEFAULT -1 CHECK(quality_seed BETWEEN -1 AND 2147483647);"))
            return false;

        if (!HasColumn("auction_escrow", "enchant_card") &&
            !Exec("ALTER TABLE auction_escrow ADD COLUMN enchant_card INTEGER NOT NULL DEFAULT 0 CHECK(enchant_card BETWEEN 0 AND 2147483647);"))
            return false;

        if (!HasColumn("auction_escrow", "deadline") &&
            !Exec("ALTER TABLE auction_escrow ADD COLUMN deadline INTEGER NOT NULL DEFAULT 0;"))
            return false;

        if (!Exec("UPDATE auction_escrow SET deadline=created_at+259200 WHERE deadline=0;"))
            return false;

        if (!HasColumn("auction_escrow", "bidder") &&
            !Exec("ALTER TABLE auction_escrow ADD COLUMN bidder INTEGER NOT NULL DEFAULT 0;"))
            return false;

        if (!HasColumn("auction_escrow", "highest_bid") &&
            !Exec("ALTER TABLE auction_escrow ADD COLUMN highest_bid INTEGER NOT NULL DEFAULT 0;"))
            return false;

        if (!HasColumn("auction_escrow", "revision") &&
            !Exec("ALTER TABLE auction_escrow ADD COLUMN revision INTEGER NOT NULL DEFAULT 0;"))
            return false;

        if (!HasColumn("auction_escrow", "fee_percent") &&
            !Exec("ALTER TABLE auction_escrow ADD COLUMN fee_percent INTEGER NOT NULL DEFAULT 5;"))
            return false;

        if (!HasColumn("auction_escrow", "settlement") &&
            !Exec("ALTER TABLE auction_escrow ADD COLUMN settlement INTEGER NOT NULL DEFAULT 0;"))
            return false;

        // s255：活动 57 可改拍卖行押金 —— 每笔挂单按上架时实际收取的押金记录（旧记录默认 10,000）
        if (!HasColumn("auction_escrow", "deposit") &&
            !Exec("ALTER TABLE auction_escrow ADD COLUMN deposit INTEGER NOT NULL DEFAULT 10000 CHECK(deposit BETWEEN 0 AND 2000000000);"))
            return false;

        return Exec("CREATE INDEX IF NOT EXISTS auction_due ON auction_escrow(closed,deadline);");
    }

    internal bool CommitAuctionLocked(long characterId, AuctionTrade trade)
    {
        if (trade is null)
            return false;

        trade.ListingLimitReached = false;
        if (!EnsureAuctionSchemaLocked())
            return false;

        AuctionEscrow row = trade.Listing;
        if (row is null || row.Seller != characterId)
            return false;

        if (trade.Cancel)
        {
            using var owner = Prepare(
                "SELECT 1 FROM auction_escrow WHERE id=?1 AND seller=?2 AND closed=0 AND deadline>CAST(strftime('%s','now') AS INTEGER);");
            if (!owner.IsValid || row.Id <= 0)
                return false;
            owner.BindInt64(1, row.Id);
            owner.BindInt64(2, characterId);
            if (!owner.StepRow())
                return false;
            owner.Reset();
            return CloseAuctionLocked(row.Id, true, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        }

        CharacterItem item = row.Item;
        if (item is null ||
            row.Id != 0 ||
            row.CreatedAt <= 0 ||
            row.CreatedAt > long.MaxValue - 259200L ||
            item.ItemKey == 0 ||
            item.ItemCount == 0 ||
            item.ItemCount > int.MaxValue ||
            row.Bid == 0 ||
            row.Bid > row.Buyout ||
            row.Buyout >= 300_000_000u)
        {
            return false;
        }

        using var limit = Prepare(
            "SELECT (SELECT count(*) FROM auction_escrow WHERE seller=c.character_id AND closed=0)," +
            "EXISTS(SELECT 1 FROM account_premiums p WHERE p.account_id=c.account_id AND p.service_id=29 AND p.expires_at>?2) " +
            "FROM characters c WHERE c.character_id=?1;");
        if (!limit.IsValid)
            return false;

        limit.BindInt64(1, characterId);
        limit.BindInt64(2, row.CreatedAt);
        if (!limit.StepRow())
            return false;

        bool hasAuctionPremium = limit.ColInt(1) != 0;
        if (limit.ColInt(0) >= (hasAuctionPremium ? 30 : 10))
        {
            trade.ListingLimitReached = true;
            return false;
        }

        // s255：活动 57 可为每笔挂单指定手续费率（0..100 字面生效）；未指定走系统默认（普通 5% / 有拍卖行优惠券 3%）。
        int fee = trade.FeePercentOverride >= 0 ? trade.FeePercentOverride : (hasAuctionPremium ? 3 : 5);
        if (fee < 0 || fee > 100)
            return false;
        uint deposit = row.DepositGold;
        if (deposit > 2_000_000_000u)
            return false;
        limit.Reset();

        using var insert = Prepare(
            "INSERT INTO auction_escrow(seller,created_at,space,slot,item,count,durability,enhance_type," +
            "enhance_value,sealed,attr,expires_at,creature_uid,bid,buyout,deadline,fee_percent,enchant_card,quality_seed,avatar_sockets,deposit) " +
            "VALUES(?1,?2,?3,?4,?5,?6,?7,?8,?9,?10,?11,?12,?13,?14,?15,?2+259200,?16,?17,?18,?19,?20);");
        if (!insert.IsValid)
            return false;

        ReadOnlySpan<long> values =
        [
            characterId,
            row.CreatedAt,
            item.Space,
            item.SlotIndex,
            item.ItemKey,
            item.ItemCount,
            item.Durability,
            item.EnhanceType,
            item.EnhanceValue,
            item.Sealed ? 1L : 0L,
            item.ItemAttr,
            item.ExpiresAt,
            item.CreatureUid,
            row.Bid,
            row.Buyout,
        ];

        for (int i = 0; i < values.Length; i++)
            insert.BindInt64(i + 1, values[i]);

        Span<byte> socketScratch = stackalloc byte[30];
        insert.BindInt(16, fee);
        insert.BindInt64(17, item.EnchantCard);
        insert.BindInt64(18, item.QualitySeed);
        insert.BindBlob(19, GetAvatarSocketsSpan(item.AvatarSockets, socketScratch));
        insert.BindInt64(20, deposit);
        return insert.StepDone();
    }

    public bool ListAuctionEscrow(long accountId, long characterId, List<AuctionEscrow> rows, byte scope = 0)
    {
        if (rows is null)
            return false;

        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || scope > 2 || !EnsureAuctionSchemaLocked())
                return false;

            using var owner = Prepare("SELECT 1 FROM characters WHERE account_id=?1 AND character_id=?2;");
            if (!owner.IsValid)
                return false;
            owner.BindInt64(1, accountId);
            owner.BindInt64(2, characterId);
            if (!owner.StepRow())
                return false;

            using var query = Prepare(
                "SELECT id,seller,created_at,space,slot,item,count,durability,enhance_type,enhance_value," +
                "sealed,attr,expires_at,creature_uid,bid,buyout,deadline,bidder,highest_bid,revision,fee_percent,deposit," +
                "(SELECT name FROM characters WHERE character_id=seller),enchant_card,quality_seed,avatar_sockets," +
                "coalesce((SELECT name FROM characters WHERE character_id=bidder),'') FROM auction_escrow WHERE " +
                "(?2=2 OR (?2=0 AND seller=?1) OR (?2=1 AND bidder=?1)) AND closed=0 AND deadline>CAST(strftime('%s','now') AS INTEGER) " +
                "AND (expires_at=0 OR expires_at>CAST(strftime('%s','now') AS INTEGER)) ORDER BY id LIMIT 10000;");
            if (!query.IsValid)
                return false;

            query.BindInt64(1, characterId);
            query.BindInt(2, scope);

            var result = new List<AuctionEscrow>();
            int status;
            while ((status = query.Step()) == raw.SQLITE_ROW)
            {
                var row = new AuctionEscrow
                {
                    Id = query.ColInt64(0),
                    Seller = query.ColInt64(1),
                    CreatedAt = query.ColInt64(2),
                    Bid = query.ColUInt(14),
                    Buyout = query.ColUInt(15),
                    Deadline = query.ColInt64(16),
                    Bidder = query.ColInt64(17),
                    HighestBid = query.ColUInt(18),
                    Revision = query.ColInt64(19),
                    FeePercent = (uint)query.ColInt(20),
                    DepositGold = (uint)Math.Clamp(query.ColInt64(21), 0, 2_000_000_000L),
                };

                CharacterItem item = row.Item;
                item.Space = query.ColByte(3);
                item.SlotIndex = query.ColUInt(4);
                item.ItemKey = query.ColUInt(5);
                item.ItemCount = query.ColUInt(6);
                item.Durability = query.ColUInt(7);
                item.EnhanceType = query.ColUInt(8);
                item.EnhanceValue = query.ColUInt(9);
                item.Sealed = query.ColInt(10) != 0;
                item.ItemAttr = query.ColByte(11);
                item.ExpiresAt = query.ColInt64(12);
                item.CreatureUid = query.ColUInt(13);

                if (!TryValidateDbClientText(query.ColText(22), 30, allowEmpty: false, out string sellerName))
                    return false;
                row.SellerName = sellerName;

                item.EnchantCard = query.ColUInt(23);
                item.QualitySeed = query.ColInt64(24);
                item.AvatarSockets = query.ColAvatarSockets(25);
                if (row.Bidder > 0 && TryValidateDbClientText(query.ColText(26), 30, allowEmpty: true, out string bidderName))
                    row.BidderName = bidderName;
                result.Add(row);
            }

            if (status != raw.SQLITE_DONE)
                return false;

            rows.Clear();
            rows.AddRange(result);
            return true;
        }
    }

    public bool AuctionAverage(uint item, byte enhancement, out uint average)
    {
        average = 0;
        lock (_mutex)
        {
            if (_db is null || item == 0 || enhancement > 31 || !EnsureAuctionSchemaLocked())
                return false;

            using var query = Prepare(
                "SELECT coalesce(sum(highest_bid)/sum(count),0) FROM auction_escrow WHERE closed=1 AND settlement=1 AND item=?1 AND (attr&31)=?2;");
            if (!query.IsValid)
                return false;

            query.BindInt64(1, item);
            query.BindInt(2, enhancement);
            if (!query.StepRow())
                return false;

            long value = query.ColInt64(0);
            if (value < 0 || value >= 300_000_000L)
                return false;

            average = (uint)value;
            return true;
        }
    }

    internal bool CloseAuctionLocked(long listingId, bool cancelled, long now)
    {
        using var read = Prepare(
            "SELECT seller,bidder,highest_bid,fee_percent,deposit,space,item,count,durability,enhance_type," +
            "enhance_value,sealed,attr,expires_at,creature_uid,enchant_card,quality_seed,avatar_sockets FROM auction_escrow WHERE id=?1 AND closed=0;");
        if (!read.IsValid)
            return false;

        read.BindInt64(1, listingId);
        if (!read.StepRow())
            return false;

        long seller = read.ColInt64(0);
        long bidder = read.ColInt64(1);
        long price = read.ColInt64(2);
        long fee = read.ColInt64(3);
        long deposit = Math.Clamp(read.ColInt64(4), 0, 2_000_000_000L);
        // s255：活动 57 可设 0~100% 手续费；旧挂单 3 / 5 仍兼容。
        if (price < 0 || price >= 300_000_000L || fee < 0 || fee > 100 || ((bidder == 0) != (price == 0)))
            return false;

        var reward = new MailAttachment { Sender = "Auction" };
        CharacterItem item = reward.Item;
        item.Space = read.ColByte(5);
        item.ItemKey = read.ColUInt(6);
        item.ItemCount = read.ColUInt(7);
        item.Durability = read.ColUInt(8);
        item.EnhanceType = read.ColUInt(9);
        item.EnhanceValue = read.ColUInt(10);
        item.Sealed = read.ColInt(11) != 0;
        item.ItemAttr = read.ColByte(12);
        item.ExpiresAt = read.ColInt64(13);
        item.CreatureUid = read.ColUInt(14);
        item.EnchantCard = read.ColUInt(15);
        item.QualitySeed = read.ColInt64(16);
        item.AvatarSockets = read.ColAvatarSockets(17);
        read.Reset();

        string key = $"auction:{listingId}";
        bool expired = item.ExpiresAt > 0 && item.ExpiresAt <= now;
        if (expired)
        {
            reward.Item = new CharacterItem();
            reward.Gold = (uint)deposit;
        }

        if (cancelled || expired || bidder == 0)
        {
            reward.Gold = cancelled && !expired ? 0u : (uint)deposit;
            reward.Subject = "拍卖物品退回";
            string prefix = expired
                ? "拍卖物品已到期，物品不再返还。"
                : cancelled
                    ? "拍卖已取消，物品已退回。"
                    : "拍卖未成交，物品已退回。";
            reward.Body = cancelled && !expired
                ? $"{prefix}撤单不返还押金。"
                : $"{prefix}返还押金：{deposit}金币。";
            if (!CreateSystemMailLocked(seller, $"{key}:return", reward))
                return false;

            if (bidder != 0)
            {
                var refund = new MailAttachment
                {
                    Sender = "Auction",
                    Gold = (uint)price,
                    Subject = "竞拍款退回",
                    Body = $"拍卖已结束且未成交，退还竞拍款：{price}金币。",
                };
                if (!CreateSystemMailLocked(bidder, $"{key}:cancel-refund", refund))
                    return false;
            }
        }
        else
        {
            reward.Subject = "竞拍成功";
            reward.Body = $"竞拍成功，成交价：{price}金币。请领取附件中的物品。";
            if (!CreateSystemMailLocked(bidder, $"{key}:item", reward))
                return false;

            long feeGold = price * fee / 100L;
            uint totalProceeds = (uint)(price - feeGold + deposit);
            var proceeds = new MailAttachment
            {
                Sender = "Auction",
                Gold = totalProceeds,
                Subject = "拍卖成交",
                Body = $"成交价：{price}金币；手续费：{feeGold}金币（{fee}%）；返还押金：{deposit}金币。合计：{totalProceeds}金币。",
            };
            if (!CreateSystemMailLocked(seller, $"{key}:proceeds", proceeds))
                return false;
        }

        using var close = Prepare("UPDATE auction_escrow SET closed=1,revision=revision+1,settlement=?2 WHERE id=?1 AND closed=0;");
        if (!close.IsValid || now <= 0)
            return false;

        close.BindInt64(1, listingId);
        close.BindInt(2, expired ? 4 : cancelled ? 3 : bidder != 0 ? 1 : 2);
        return close.StepDone() && Changes() == 1;
    }

    public byte BidAuction(long accountId, long characterId, long listingId, uint amount, out uint balance)
    {
        balance = 0;
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || listingId <= 0 || amount == 0 || amount >= 300_000_000u)
                return 150;
            if (!EnsureAuctionSchemaLocked() || !EnsureMailSchemaLocked())
                return 151;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return 151;

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using var owner = Prepare("SELECT gold FROM characters WHERE character_id=?1 AND account_id=?2;");
            if (!owner.IsValid)
                return 151;
            owner.BindInt64(1, characterId);
            owner.BindInt64(2, accountId);
            if (!owner.StepRow())
                return 152;
            long gold = owner.ColInt64(0);
            owner.Reset();
            if (gold < amount)
                return 145;

            using var listing = Prepare(
                "SELECT seller,bid,buyout,bidder,highest_bid,revision FROM auction_escrow " +
                "WHERE id=?1 AND closed=0 AND deadline>?2 AND (expires_at=0 OR expires_at>?2);");
            if (!listing.IsValid)
                return 151;
            listing.BindInt64(1, listingId);
            listing.BindInt64(2, now);
            if (!listing.StepRow())
                return 154;

            long seller = listing.ColInt64(0);
            long starting = listing.ColInt64(1);
            long buyout = listing.ColInt64(2);
            long bidder = listing.ColInt64(3);
            long previous = listing.ColInt64(4);
            long revision = listing.ColInt64(5);
            listing.Reset();

            if (seller == characterId)
                return 153;

            long minimum = bidder != 0 ? (long)((double)previous * (double)1.05f) : starting;
            if (amount > buyout || amount < starting || (bidder != 0 && amount <= previous) || (amount != buyout && amount < minimum))
                return 155;

            using var debit = Prepare("UPDATE characters SET gold=gold-?3 WHERE character_id=?1 AND account_id=?2 AND gold>=?3;");
            if (!debit.IsValid)
                return 151;
            debit.BindInt64(1, characterId);
            debit.BindInt64(2, accountId);
            debit.BindInt64(3, amount);
            if (!debit.StepDone() || Changes() != 1)
                return 145;

            if (bidder != 0)
            {
                var refund = new MailAttachment
                {
                    Sender = "Auction",
                    Gold = (uint)previous,
                    Subject = "竞拍款退回",
                    Body = $"您的出价已被新的出价替代，退还原竞拍款：{previous}金币。",
                };
                string key = $"auction:{listingId}:outbid:{revision}";
                if (!CreateSystemMailLocked(bidder, key, refund))
                    return 151;
            }

            using var update = Prepare(
                "UPDATE auction_escrow SET bidder=?2,highest_bid=?3,revision=revision+1 " +
                "WHERE id=?1 AND closed=0 AND revision=?4 AND deadline>?5;");
            if (!update.IsValid)
                return 151;
            update.BindInt64(1, listingId);
            update.BindInt64(2, characterId);
            update.BindInt64(3, amount);
            update.BindInt64(4, revision);
            update.BindInt64(5, now);
            if (!update.StepDone() || Changes() != 1)
                return 154;

            if (amount == buyout && !CloseAuctionLocked(listingId, false, now))
                return 151;

            if (!tx.Commit())
                return 151;

            balance = (uint)(gold - amount);
            return 0;
        }
    }

    public bool ExpireAuctions()
    {
        lock (_mutex)
        {
            if (_db is null || !EnsureAuctionSchemaLocked() || !EnsureMailSchemaLocked())
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using var due = Prepare(
                "SELECT id FROM auction_escrow WHERE closed=0 AND (deadline<=?1 OR (expires_at>0 AND expires_at<=?1)) ORDER BY deadline,id LIMIT 32;");
            if (!due.IsValid)
                return false;
            due.BindInt64(1, now);

            var ids = new List<long>(32);
            int status;
            while ((status = due.Step()) == raw.SQLITE_ROW)
                ids.Add(due.ColInt64(0));

            if (status != raw.SQLITE_DONE)
                return false;
            due.Reset();

            foreach (long id in ids)
            {
                if (!CloseAuctionLocked(id, false, now))
                    return false;
            }

            return tx.Commit();
        }
    }
}
