#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameSession
{
    internal ushort? EconomySequence;
}

public sealed partial class GameServer
{
    // Both the 164 and 168 byte option tails encode the first four odd options.
    // Unknown non-odd extensions retain the local category/search behaviour.
    private sealed record OddSearch(byte[] Options, byte[] Minimum, uint Power)
    {
        internal static OddSearch? Read(byte[] body, ushort opcode)
        {
            if (body[0] != 0) return null;
            int start=opcode==186 ? 19+8*body[7] : 21;
            if (body.Length<start+20) return null;
            var tail=body.AsSpan(start);
            if (tail[..4].IndexOfAnyExcept((byte)0) >= 0 || tail[6..8].IndexOfAnyExcept((byte)0) >= 0 ||
                tail[20..].IndexOfAnyExcept((byte)0) >= 0) return null;
            int count = BitConverter.ToUInt16(tail[4..]);
            uint power = BitConverter.ToUInt32(tail[16..]);
            if (count > 4 || count == 0 && power == 0) return null;
            for (int i = 0; i < 4; i++)
                if (i < count ? tail[8 + i] == 0 : tail[8 + i] != 0 || tail[12 + i] != 0) return null;
            return new(tail.Slice(8, count).ToArray(), tail.Slice(12, count).ToArray(), power);
        }

        internal bool Matches(AuctionListing row)
        {
            var catalog = MiangCatalog.Current;
            var def = catalog.FindOdd(row.ItemId);
            if (def == null || row.RawItem is not { Length: 153 } raw) return false;
            if (Power > 0 && (def.Real || catalog.VirtualOddPower(raw) < Power)) return false;
            // Filters carry the common client option code, whereas the PVF
            // stores independent one-based indexes for real and virtual jades.
            var preview = JadeWire.ForClient(raw);
            int used = 0;
            int Value(byte b) => def.Real ? unchecked((sbyte)b) : b;
            for (int i = 0; i < Options.Length; i++)
            {
                int best = -1;
                for (int j = 0; j < 4; j++)
                {
                    if ((used & (1 << j)) != 0 || preview[128 + j] != Options[i] ||
                        Value(raw[132 + j]) < Value(Minimum[i])) continue;
                    if (best < 0 || Value(raw[132 + j]) < Value(raw[132 + best])) best = j;
                }
                if (best < 0) return false;
                used |= 1 << best;
            }
            return true;
        }
    }

    // The client retains up to sixty rows per request, paging locally in tens.
    // Do not replace an earlier page when the UI prefetches a later one.
    private sealed class AuctionBook(int character, string account)
    {
        private sealed record Quote(uint Offset, long Item, long Count, uint Price,
            long Listed, long Expiry, uint Bid, int Bidder, int Seller, ulong Revision)
        {
            internal static Quote From(uint offset, AuctionListing row) =>
                new(offset, row.ItemId, row.Count, row.UnitPrice, row.ListedAt, row.IsBot ? 0 : row.ExpiresAt,
                    row.TopBidPrice, row.TopBidderCharId, row.SellerCharId, row.Revision);
        }
        private sealed record Receipt(ushort Opcode, ushort Sequence, byte[] Body, long Frame, byte[]? Reply);
        private readonly Dictionary<ulong, Quote> _quotes = new();
        private readonly OrderedDictionary<uint, ulong[]> _pages = new();
        private readonly Queue<Receipt> _receipts = new();
        private byte[]? _query;
        private ushort _opcode;
        private ushort? _searchSequence;
        internal bool OwnedBy(GameSession session) => character == session.Selected?.Id && account == session.Account &&
            (_query == null || session.AuctionSearchRequest != null);

        private void Drop(uint offset)
        {
            if (!_pages.Remove(offset, out var ids)) return;
            foreach (ulong id in ids)
                if (_quotes.TryGetValue(id, out var q) && q.Offset == offset) _quotes.Remove(id);
        }

        internal void Page(ushort opcode, byte[] body, uint offset, List<AuctionListing> rows, bool refresh, ushort? sequence)
        {
            byte[] query = (byte[])body.Clone();
            query.AsSpan(1, 4).Clear();
            if (!refresh && offset == 0 || opcode != _opcode || !query.AsSpan().SequenceEqual(_query))
            {
                _quotes.Clear();
                _pages.Clear();
                _query = query;
                _opcode = opcode;
            }
            if (!refresh) _searchSequence = sequence;
            Drop(offset);
            if (_pages.Count >= 512) Drop(_pages.GetAt(0).Key);
            _pages.Add(offset, rows.Select(row => row.Id).ToArray());
            foreach (var row in rows) _quotes[row.Id] = Quote.From(offset, row);
        }

        internal bool Current(AuctionListing row, ushort? sequence, bool bid)
        {
            // Local legacy callers can invoke a handler without a decoded packet.
            // A live C334 must refer to a row seen by this character in this search.
            if (_query == null) return bid || !sequence.HasValue;
            if (_searchSequence.HasValue && sequence.HasValue &&
                unchecked((ushort)(sequence.Value - _searchSequence.Value)) is 0 or >= 32768) return false;
            // The My Bids tab can issue C185 without a search. If the client
            // did see this stack, a partial sale must not turn a bid into a buyout.
            if (!_quotes.TryGetValue(row.Id, out var quote)) return bid;
            var current = Quote.From(quote.Offset, row);
            if (bid && current.Bid > quote.Bid)
                quote = quote with { Bid = current.Bid, Bidder = current.Bidder, Revision = current.Revision };
            return quote == current;
        }

        internal void Update(AuctionListing row)
        {
            if (row.Count == 0) _quotes.Remove(row.Id);
            else if (_quotes.TryGetValue(row.Id, out var quote)) _quotes[row.Id] = Quote.From(quote.Offset, row);
        }

        // null = new order. The u16 counter may wrap; old requests outside the
        // receipt window must not become valid again during a long split buy.
        internal bool? Replay(ushort op, ushort? sequence, byte[] body, long frame, out byte[]? reply)
        {
            reply = null;
            if (!sequence.HasValue) return null;
            while (_receipts.TryPeek(out var first) && frame - first.Frame >= 32768) _receipts.Dequeue();
            foreach (var r in _receipts)
            {
                if (r.Sequence != sequence.Value) continue;
                if (r.Opcode != op || !r.Body.AsSpan().SequenceEqual(body)) return false;
                reply = r.Reply;
                return true;
            }
            if (_receipts.Count != 0 && unchecked((ushort)(sequence.Value - _receipts.Last().Sequence)) > 32767)
                return false;
            return null;
        }

        internal void Record(ushort op, ushort? sequence, byte[] body, long frame, byte[]? reply = null)
        {
            if (!sequence.HasValue) return;
            if (_receipts.Count == 64) _receipts.Dequeue();
            _receipts.Enqueue(new(op, sequence.Value, (byte[])body.Clone(), frame, reply));
        }
    }

    private readonly ConditionalWeakTable<GameSession, AuctionBook> _books = new();
    private AuctionBook Book(GameSession session)
    {
        if (_books.TryGetValue(session, out var book) && book.OwnedBy(session)) return book;
        book = new AuctionBook(session.Selected!.Id, session.Account!);
        _books.AddOrUpdate(session, book);
        session.AuctionSearchRequest = null;
        return book;
    }

    // Capture identity and sequence before any wait. A switch or replacement
    // session while waiting must never apply the queued order to a different hero.
    private readonly record struct AuctionRequest(int Character, string Account, ushort? Sequence, long Frame)
    {
        internal static AuctionRequest From(GameSession s) => new(s.Selected!.Id, s.Account!, s.EconomySequence, s.EpicFrame);
        internal bool OwnedBy(GameSession s) => Character == s.Selected?.Id && Account == s.Account;
    }

    private async Task<bool> StopRepeatedListingAsync(Stream output, GameSession s, AuctionRequest request,
        ushort op, byte[] body)
    {
        byte[]? reply = null;
        if (request.OwnedBy(s) && CurrentPlayer(s) && !_gmMailboxReadFailed)
        {
            var repeated = Book(s).Replay(op, request.Sequence, body, request.Frame, out reply);
            if (!repeated.HasValue) return false;
        }
        await SendAsync(output, s, 1, op, reply ?? Packets.Fail(20), "auction-listing-replay");
        return true;
    }

    private async Task ExecuteAuctionOrderAsync(Stream stream, GameSession s, byte[] body, ushort op)
    {
        bool bid = op == 185;
        byte mode = bid && body.Length != 0 && body[0] == 1 ? (byte)1 : (byte)0;
        byte[] Response(bool ok) => bid ? AuctionBidResponse(mode, ok) : ok ? [1] : Packets.Fail(20);
        if (!CurrentPlayer(s) || (bid ? body.Length != 17 || body[0] > 1 : body.Length != 20))
        {
            await SendAsync(stream, s, 1, op, Response(false), "auction-order-invalid");
            return;
        }
        uint price = BitConverter.ToUInt32(body, bid ? 1 : 0);
        uint count = bid ? 1u : BitConverter.ToUInt32(body, 4);
        ulong listing = BitConverter.ToUInt64(body, bid ? 5 : 8);
        uint item = BitConverter.ToUInt32(body, bid ? 13 : 16);
        var request = AuctionRequest.From(s);
        var live = await EnsureAuctionStateAsync();
        var alarms = new List<int>();
        bool success = false, refresh = false;
        await _auctionLock.WaitAsync();
        try
        {
            if (request.OwnedBy(s) && CurrentPlayer(s) && !_gmMailboxReadFailed && listing != 0 && price != 0 && count != 0)
            {
                var book = Book(s);
                if (book.Replay(op, request.Sequence, body, request.Frame, out _) is bool replay) success = replay;
                else
                {
                    success = SettleAuctionOrder(live, s, book, request.Sequence, bid, listing, item, price, count, alarms, out refresh);
                    if (success) book.Record(op, request.Sequence, body, request.Frame);
                }
            }
        }
        finally { _auctionLock.Release(); }
        await SendAsync(stream, s, 1, op, Response(success), "auction-order");
        if (!success) return;
        foreach (int id in alarms.Distinct()) await AlarmMailboxAsync(id);
        if (refresh) await RefreshAuctionSearchAsync(stream, s);
    }

    // Caller owns _auctionLock. Stage a complete order, including all escrow
    // refunds, proceeds and attachments, before touching a single balance.
    private bool SettleAuctionOrder(AuctionState live, GameSession s, AuctionBook book, ushort? sequence, bool bid,
        ulong listing, uint item, uint price, uint count, List<int> alarms, out bool refresh)
    {
        refresh = false;
        int index = live.Listings.FindIndex(l => l.Id == listing);
        if (index < 0) return false;
        var row = live.Listings[index].Copy();
        long now = AuctionNow();
        int id = s.Selected!.Id;
        string account = s.Account!;
        if (row.ExpiresAt <= now || !row.IsConsignment && row.ItemId != item || !row.IsBot && row.SellerCharId == id ||
            row.Count is <= 0 or > int.MaxValue || count > row.Count ||
            (row.TopBidPrice == 0) != (row.TopBidderCharId == 0)) return false;

        _store.RequireGmRosterStorage();
        var buyer = _store.FindCharacter(id);
        if (buyer == null || buyer.AccountId != account) return false;
        if (row.IsConsignment)
            return !bid && count==1 && price==row.CeraAmount &&
                item == row.ItemId &&
                CompleteConsignment(live, s, buyer, row, index, alarms);

        if (item == 0 || !ValidAuctionInstance(row) || row.UnitPrice == 0 ||
            row.UnitPrice * row.Count != row.TotalPrice || row.TopBidPrice >= row.TotalPrice ||
            row.TopBidderCharId == id && row.TopBidderAccount != account) return false;
        if (!book.Current(row, sequence, bid)) return false;
        if (!bid && (row.TopBidPrice != 0 ||
            (long)row.UnitPrice * count != price || MiangAuction.Handles(row.ItemId) && count != 1)) return false;
        bool raise = bid && price < row.TotalPrice;
        if (raise && (row.IsBot || row.TopBidPrice != 0 && (long)price < row.TopBidPrice + (long)AuctionBotMinBidStep))
            return false;
        long cost = bid && !raise ? row.TotalPrice : price;
        long debit = cost - (row.TopBidderCharId == id ? row.TopBidPrice : 0L);
        var paid = debit < 0 ? null : CharStore.EconomyGold(buyer, -debit);
        if (paid == null) return false;

        var next = live.Fork(true);
        row.Revision = checked(row.Revision + 1);
        next.Listings[index] = row;
        if (row.TopBidderCharId != 0 && row.TopBidderCharId != id)
        {
            CreateAuctionMail(next, row.TopBidderCharId, row.TopBidderAccount, "拍卖行", "出价已退回",
                $"挂单 {row.Id} 的托管出价 {row.TopBidPrice} 金币已退至本邮件。", row.TopBidPrice, 0, null);
            alarms.Add(row.TopBidderCharId);
        }
        if (raise)
        {
            foreach (var old in next.Bids.Where(b => b.ListingId == listing)) old.Refunded = true;
            next.Bids.Add(new AuctionBid { Id = next.NextId++, ListingId = listing, BidderCharId = id,
                BidderAccount = account, Price = price, At = now });
            row.TopBidPrice = price;
            row.TopBidderCharId = id;
            row.TopBidderAccount = account;
            AddAuctionHistory(next, id, "bid", item, 1, price, 0, $"listing={listing}");
        }
        else
        {
            long amount = bid ? row.Count : count;
            long fee = cost * AuctionDealFeePermille / 1000;
            if (row.IsBot) next.BotGoldPool = checked(next.BotGoldPool + cost - fee);
            else
            {
                CreateAuctionMail(next, row.SellerCharId, row.SellerAccount, "拍卖行", "你的物品已售出",
                    $"物品 {item}×{amount} 已售出，成交价 {cost} 金币，扣除 5% 手续费 {fee} 金币，实得 {cost - fee} 金币。",
                    cost - fee, 0, null);
                alarms.Add(row.SellerCharId);
                AddAuctionHistory(next, row.SellerCharId, "sell", item, amount, cost - fee, 0, $"listing={listing} fee={fee}");
            }
            CreateAuctionMail(next, id, account, "拍卖行", "你买到了物品",
                $"你在拍卖行以 {cost} 金币买到了物品 {item}×{amount}（单价 {row.UnitPrice} 金币）。请到邮箱领取。",
                0, 0, [(item, amount)], row.RawItem);
            alarms.Add(id);
            AddAuctionHistory(next, id, "buy", item, amount, cost, 0, $"listing={listing}");
            row.Count -= amount;
            row.TotalPrice = checked((uint)(row.UnitPrice * row.Count));
            if (row.Count == 0)
            {
                next.Listings.RemoveAt(index);
                next.Bids.RemoveAll(b => b.ListingId == listing);
            }
        }
        var saved = PublishEconomy(live, next, true, new(buyer, paid));
        if (saved == null) return false;
        RefreshAuctionSelected(s, saved);
        book.Update(row);
        refresh = !raise;
        return true;
    }

    private bool CompleteConsignment(AuctionState live, GameSession s, CharRow buyer, AuctionListing row,
        int index, List<int> alarms)
    {
        if (row.ConsignDir is not (0 or 1) || row.Count != 1 || row.TopBidPrice != 0 || row.IsBot ||
            row.CeraAmount is <= 0 or > int.MaxValue || row.GoldAmount is <= 0 or > int.MaxValue ||
            row.GoldAmount != row.CeraAmount * AuctionConsignmentRate) return false;
        var seller = _store.FindCharacter(row.SellerCharId);
        if (seller == null || seller.AccountId != row.SellerAccount || seller.AccountId == buyer.AccountId) return false;
        bool buyGold = row.ConsignDir == 0;
        int cera = (int)row.CeraAmount;
        var paid = CharStore.EconomyGold(buyer, buyGold ? row.GoldAmount : -row.GoldAmount);
        var received = CharStore.EconomyGold(seller, buyGold ? 0 : row.GoldAmount);
        if (paid == null || received == null) return false;
        var next = live.Fork(true);
        next.Listings.RemoveAt(index);
        foreach (var participant in new[] { buyer, seller })
        {
            bool buysGold = (participant == buyer) == buyGold;
            string note = buysGold ? $"以 {cera} 点券获得 {row.GoldAmount} 金币" : $"以 {row.GoldAmount} 金币获得 {cera} 点券";
            CreateAuctionMail(next, participant.Id, participant.AccountId, "金币寄售行", "寄售已成交",
                $"你在金币寄售行{note}，已到账。", 0, 0, null);
            AddAuctionHistory(next, participant.Id, participant == buyer ? "buy" : "consign",
                0, 1, row.GoldAmount, cera, buysGold ? "bought gold" : "sold gold");
            alarms.Add(participant.Id);
        }
        var result = PublishEconomy(live, next, true, new(buyer, paid, buyGold ? -cera : cera),
            new(seller, received, buyGold ? cera : 0));
        if (result == null) return false;
        RefreshAuctionOnline(seller.Id, received);
        RefreshAuctionSelected(s, result);
        return true;
    }
}
