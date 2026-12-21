using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private sealed class TradeOfferItem
    {
        public ushort TradeSlot;
        public byte SourceList;
        public int SourceSlot;
        public long ItemId;
        public long Count;
    }

    private sealed class PlayerTrade
    {
        public int InitiatorChar;
        public int TargetChar;
        public bool Accepted;
        public byte InitiatorStage;
        public byte TargetStage;
        public long ExpiresAt;
        public long InitiatorGold;
        public long TargetGold;
        public readonly List<TradeOfferItem> InitiatorOffers = new();
        public readonly List<TradeOfferItem> TargetOffers = new();
    }

    private readonly Dictionary<int, PlayerTrade> _tradeByChar = new();
    private readonly SemaphoreSlim _tradeGate = new(1, 1);
    private const int TradeLifetimeSeconds = 120;

    private static long TradeNow() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private GameSession? LivePlayer(int charId)
        => _online.TryGetValue(charId, out var session) && CurrentPlayer(session) ? session : null;

    private bool TradeEligible(GameSession s)
        => CurrentPlayer(s) && s.Selected != null && s.Phase == "Town" && s.Stream != null && s.DungeonId == 0;

    private bool TradePairLive(GameSession a, GameSession b, PlayerTrade t)
    {
        if (a?.Selected == null || b?.Selected == null || a.Stream == null || b.Stream == null) return false;
        int ida = a.Selected.Id, idb = b.Selected.Id;
        if (!((ida == t.InitiatorChar && idb == t.TargetChar) || (ida == t.TargetChar && idb == t.InitiatorChar))) return false;
        if (t.ExpiresAt <= TradeNow()) return false;
        if (!TradeEligible(a) || !TradeEligible(b)) return false;
        if (a.Selected.AccountId == b.Selected.AccountId) return false;
        if (BlockedPair(a, b)) return false;
        return SharesTown(a, b);
    }

    private GameSession? TradePeer(PlayerTrade t, int charId)
    {
        int other = charId == t.InitiatorChar ? t.TargetChar : t.InitiatorChar;
        return LivePlayer(other);
    }

    private void RemoveTrade(PlayerTrade t)
    {
        _tradeByChar.Remove(t.InitiatorChar);
        _tradeByChar.Remove(t.TargetChar);
    }

    private async Task SendTradeInventoryAsync(GameSession session)
    {
        if (session.Stream == null || session.Selected == null) return;
        var row = session.Selected;
        byte[] bag = Packets.ItemMain13Town((uint)Math.Max(0, CharStore.GetGold(row)),
            CharStore.GetInventory(row), (ushort)CharStore.GetExpansionExtraSlots(row),
            CharStore.GetUnsealed(row), CharStore.GetDurability(row),
            CharStore.GetItemEnchant(row), CharStore.GetBagSortLocks(row));
        await SendToSessionAsync(session, 0, 13, bag, "trade-bag13");
    }

    private async Task CancelTradeCoreAsync(PlayerTrade t, string reason)
    {
        RemoveTrade(t);
        var sides = new[]
        {
            (Session: LivePlayer(t.InitiatorChar), Offers: t.InitiatorOffers, Gold: t.InitiatorGold),
            (Session: LivePlayer(t.TargetChar), Offers: t.TargetOffers, Gold: t.TargetGold)
        };
        foreach (var side in sides)
        {
            var session = side.Session;
            if (session == null || session.Stream == null) continue;
            var rows = side.Offers.Select(o => (o.TradeSlot, o.SourceList, (ushort)o.SourceSlot)).ToList();
            if (side.Gold > 0) rows.Add((0, (byte)0, (ushort)0));
            var body = new List<byte>();
            Wire.PutU16(body, checked((ushort)rows.Count));
            foreach (var r in rows)
            {
                Wire.PutU16(body, r.Item1);
                body.Add(r.Item2);
                Wire.PutU16(body, r.Item3);
            }
            await SendToSessionAsync(session, 0, 16, body.ToArray(), "trade-cancel16");
            await SendTradeInventoryAsync(session);
        }
        _log.Write($"DIAG player-trade-cancel reason={reason} a={t.InitiatorChar} b={t.TargetChar}");
    }

    private async Task PruneTradeAsync(int charId)
    {
        if (_tradeByChar.TryGetValue(charId, out var t))
        {
            var a = LivePlayer(t.InitiatorChar);
            var b = LivePlayer(t.TargetChar);
            if (t.ExpiresAt <= TradeNow() || a == null || b == null || !TradePairLive(a, b, t))
                await CancelTradeCoreAsync(t, "pruned");
        }
    }

    internal async Task CancelPlayerTradeForSessionAsync(GameSession session)
    {
        if (session.Selected == null) return;
        await _tradeGate.WaitAsync();
        try
        {
            if (_tradeByChar.TryGetValue(session.Selected.Id, out var t))
                await CancelTradeCoreAsync(t, "session-close");
        }
        finally { _tradeGate.Release(); }
    }

    private async Task HandleTradeInviteAsync(Stream stream, GameSession inviter, byte[] body)
    {
        if (body.Length != 11 || body[2] != 1) return;
        ushort targetId = BinaryPrimitives.ReadUInt16LittleEndian(body);
        await _tradeGate.WaitAsync();
        try
        {
            if (!_store.PostgresUp || !TradeEligible(inviter) || inviter.Selected == null)
            {
                await SendAsync(stream, inviter, 1, 10, Packets.Fail(20), "trade-invite-invalid");
                return;
            }
            var target = LivePlayer(targetId);
            if (target == null || target == inviter || target.Selected == null || !TradeEligible(target) ||
                target.Selected.AccountId == inviter.Selected.AccountId ||
                BlockedPair(inviter, target) || !SharesTown(inviter, target))
            {
                await SendAsync(stream, inviter, 1, 10, Packets.Fail(20), "trade-invite-reject");
                return;
            }
            await PruneTradeAsync(inviter.Selected.Id);
            await PruneTradeAsync(target.Selected.Id);
            if (_tradeByChar.ContainsKey(inviter.Selected.Id) || _tradeByChar.ContainsKey(target.Selected.Id))
            {
                await SendAsync(stream, inviter, 1, 10, Packets.Fail(20), "trade-invite-busy");
                return;
            }
            var trade = new PlayerTrade
            {
                InitiatorChar = inviter.Selected.Id,
                TargetChar = target.Selected.Id,
                ExpiresAt = TradeNow() + TradeLifetimeSeconds
            };
            _tradeByChar[inviter.Selected.Id] = trade;
            _tradeByChar[target.Selected.Id] = trade;
            if (!inviter.KnownTownActors.ContainsKey(target.Selected.Id)) await SendTownPeerInfoAsync(inviter, target);
            if (!target.KnownTownActors.ContainsKey(inviter.Selected.Id)) await SendTownPeerInfoAsync(target, inviter);
            await SendAsync(stream, inviter, 1, 10, new byte[] { 1 }, "trade-invite-ack10");
            uint inviterGold = (uint)Math.Clamp(CharStore.GetGold(inviter.Selected), 0, int.MaxValue);
            var invitation = new List<byte>(11);
            Wire.PutU16(invitation, (ushort)inviter.Selected.Id);
            invitation.Add(1);
            Wire.PutU32(invitation, inviterGold);
            Wire.PutU32(invitation, 0);
            await SendToSessionAsync(target, 0, 7, invitation.ToArray(), "trade-invite7");
            _log.Write($"DIAG player-trade-invite from={inviter.Selected.Id} to={target.Selected.Id}");
        }
        finally { _tradeGate.Release(); }
    }

    private async Task HandleTradeReplyAsync(Stream stream, GameSession responder, byte[] body)
    {
        if (body.Length is not (7 or 9) || body[2] != 1 || responder.Selected == null) return;
        ushort peerId = BinaryPrimitives.ReadUInt16LittleEndian(body);
        uint value = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(3));
        ushort? refusal = body.Length == 9 ? BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(7)) : null;
        await _tradeGate.WaitAsync();
        try
        {
            if (!_tradeByChar.TryGetValue(responder.Selected.Id, out var trade) || trade.InitiatorChar == responder.Selected.Id)
            {
                await SendAsync(stream, responder, 1, 11, Packets.Fail(20), "trade-reply-missing");
                return;
            }
            if (peerId != trade.InitiatorChar) return;
            var initiator = LivePlayer(trade.InitiatorChar);
            if (initiator == null || !TradePairLive(initiator, responder, trade))
            {
                await CancelTradeCoreAsync(trade, "reply-stale");
                await SendAsync(stream, responder, 1, 11, Packets.Fail(20), "trade-reply-stale");
                return;
            }
            if (refusal is 0x85 or 0x13)
            {
                await SendAsync(stream, responder, 1, 11, new byte[] { 0, 2, 0, 1 }, refusal == 0x85 ? "trade-decline11" : "trade-autorefuse11");
                await CancelTradeCoreAsync(trade, "declined");
                return;
            }
            if (trade.Accepted)
            {
                var replay = new List<byte> { 1 };
                Wire.PutU16(replay, (ushort)trade.InitiatorChar);
                replay.Add(1); replay.Add(0);
                await SendAsync(stream, responder, 1, 11, replay.ToArray(), "trade-reply-replay11");
                return;
            }
            _ = value;
            trade.Accepted = true;
            trade.ExpiresAt = TradeNow() + TradeLifetimeSeconds;
            if (!responder.KnownTownActors.ContainsKey(trade.InitiatorChar)) await SendTownPeerInfoAsync(responder, initiator);
            if (!initiator.KnownTownActors.ContainsKey(trade.TargetChar)) await SendTownPeerInfoAsync(initiator, responder);
            var ack = new List<byte> { 1 };
            Wire.PutU16(ack, (ushort)trade.InitiatorChar);
            ack.Add(1);
            ack.Add(0);
            await SendAsync(stream, responder, 1, 11, ack.ToArray(), "trade-accept11");
            uint responderGold = (uint)Math.Clamp(CharStore.GetGold(responder.Selected), 0, int.MaxValue);
            var notice = new List<byte>(12);
            Wire.PutU16(notice, (ushort)trade.TargetChar);
            notice.Add(1);
            Wire.PutU32(notice, responderGold);
            notice.Add(0);
            Wire.PutU32(notice, 0);
            await SendToSessionAsync(initiator, 0, 8, notice.ToArray(), "trade-accept8");
            _log.Write($"DIAG player-trade-accepted a={trade.InitiatorChar} b={trade.TargetChar}");
        }
        finally { _tradeGate.Release(); }
    }

    private async Task<bool> HandlePlayerTradeMoveAsync(Stream stream, GameSession session, byte[] body)
    {
        if (body.Length != 28) return false;
        byte srcList = body[0];
        int off = 1;
        ushort srcSlot = Wire.ReadU16(body, ref off);
        uint srcInstance = Wire.ReadU32(body, ref off);
        uint count = Wire.ReadU32(body, ref off);
        byte dstList = body[11];
        off = 12;
        ushort dstSlot = Wire.ReadU16(body, ref off);
        uint dstInstance = Wire.ReadU32(body, ref off);
        uint dstStack = Wire.ReadU32(body, ref off);
        uint actor = Wire.ReadU32(body, ref off);
        if (srcList != 4 && dstList != 4) return false;
        await _tradeGate.WaitAsync();
        try
        {
            if (session.Selected == null || !_tradeByChar.TryGetValue(session.Selected.Id, out var trade))
            {
                await SendAsync(stream, session, 1, 19, Packets.MoveItemspaceFail(2, srcList, dstList, srcInstance), "trade-move-notrade");
                return true;
            }
            var peer = TradePeer(trade, session.Selected.Id);
            if (peer == null || peer.Selected == null || peer.Stream == null || !trade.Accepted || !TradePairLive(session, peer, trade))
            {
                await CancelTradeCoreAsync(trade, "move-stale");
                await SendAsync(stream, session, 1, 19, Packets.MoveItemspaceFail(2, srcList, dstList, srcInstance), "trade-move-stale");
                return true;
            }
            bool initiator = session.Selected.Id == trade.InitiatorChar;
            var offers = initiator ? trade.InitiatorOffers : trade.TargetOffers;
            long ownGold = initiator ? trade.InitiatorGold : trade.TargetGold;
            _ = dstInstance; _ = dstStack; _ = actor;

            async Task<bool> RejectMove()
            {
                await SendAsync(stream, session, 1, 19, Packets.MoveItemspaceFail(2, srcList, dstList, srcInstance), "trade-move-reject");
                return true;
            }

            // Put gold into the trade offer.
            if (srcList == 0 && dstList == 4 && srcSlot == 0 && srcInstance == 0 && dstSlot == 0 && dstInstance == 0 && count <= int.MaxValue)
            {
                if (count > (uint)Math.Max(0, CharStore.GetGold(session.Selected))) return await RejectMove();
                trade.ExpiresAt = TradeNow() + TradeLifetimeSeconds;
                if (initiator) trade.InitiatorGold = count; else trade.TargetGold = count;
                await SendAsync(stream, session, 1, 19, Packets.MoveItemspaceAck(srcList, srcSlot, count, dstList, dstSlot), "trade-gold19");
                await SendToSessionAsync(peer, 0, 15, Packets.TradeGold153(count), "trade-gold15");
                return true;
            }

            // Take gold back out of the trade offer.
            if (srcList == 4 && srcSlot == 0 && dstList == 0 && srcInstance == 0 && (dstSlot == 0 || dstSlot == ushort.MaxValue))
            {
                if (ownGold <= 0) return await RejectMove();
                uint oldGold = (uint)Math.Min(ownGold, int.MaxValue);
                trade.ExpiresAt = TradeNow() + TradeLifetimeSeconds;
                if (initiator) trade.InitiatorGold = 0; else trade.TargetGold = 0;
                await SendAsync(stream, session, 1, 19, Packets.MoveItemspaceAck(srcList, srcSlot, oldGold, dstList, (ushort)0), "trade-return-gold19");
                await SendToSessionAsync(peer, 0, 15, Packets.TradeGold153(0), "trade-return-gold15");
                return true;
            }

            // Offer a bag item (main bag list 0 only).
            if (srcList == 0 && dstList == 4 && srcSlot != 0)
            {
                var inventory = CharStore.GetInventory(session.Selected);
                var item = inventory.FirstOrDefault(x => x.Slot == srcSlot && x.ItemId > 0);
                if (item.ItemId == 0 || (srcInstance != 0 && item.ItemId != srcInstance) || count == 0 || count > (long)item.Count) return await RejectMove();
                if (offers.Any(o => o.SourceSlot == srcSlot && o.SourceList == 0)) return await RejectMove();
                ushort tradeSlot;
                if (dstSlot == 0 || dstSlot == ushort.MaxValue)
                {
                    int free = Enumerable.Range(3, 9).FirstOrDefault(n => offers.All(o => o.TradeSlot != n));
                    if (free == 0) return await RejectMove();
                    tradeSlot = (ushort)free;
                }
                else
                {
                    if (dstSlot is < 3 or > 11 || offers.Any(o => o.TradeSlot == dstSlot)) return await RejectMove();
                    tradeSlot = dstSlot;
                }
                offers.Add(new TradeOfferItem { TradeSlot = tradeSlot, SourceList = 0, SourceSlot = srcSlot, ItemId = item.ItemId, Count = count });
                trade.ExpiresAt = TradeNow() + TradeLifetimeSeconds;
                await SendAsync(stream, session, 1, 19, Packets.MoveItemspaceAck(srcList, srcSlot, count, dstList, tradeSlot), "trade-offer19");
                byte[] preview = Packets.TradePreview153(session.Selected, srcSlot, item.ItemId, count, tradeSlot);
                await SendToSessionAsync(peer, 0, 15, preview, "trade-offer15");
                _log.Write($"DIAG player-trade-offer char={session.Selected.Id} slot={srcSlot} item={item.ItemId} count={count} tradeSlot={tradeSlot}");
                return true;
            }

            // Take an offered item back.
            if (srcList == 4 && srcSlot != 0 && dstList is 0 or 47 or 48)
            {
                var offer = offers.FirstOrDefault(o => o.TradeSlot == srcSlot);
                if (offer == null || (srcInstance != 0 && offer.ItemId != srcInstance) || dstList != offer.SourceList) return await RejectMove();
                if (dstSlot != 0 && dstSlot != ushort.MaxValue && dstSlot != offer.SourceSlot) return await RejectMove();
                if (count != 0 && count != offer.Count) return await RejectMove();
                offers.Remove(offer);
                trade.ExpiresAt = TradeNow() + TradeLifetimeSeconds;
                await SendAsync(stream, session, 1, 19, Packets.MoveItemspaceAck(srcList, srcSlot, (uint)offer.Count, dstList, (ushort)offer.SourceSlot), "trade-return19");
                await SendToSessionAsync(peer, 0, 15, Packets.TradeRemove153(srcSlot), "trade-return15");
                _log.Write($"DIAG player-trade-return char={session.Selected.Id} tradeSlot={srcSlot} item={offer.ItemId}");
                return true;
            }
            return await RejectMove();
        }
        finally { _tradeGate.Release(); }
    }

    private async Task HandleTradeStateAsync(Stream stream, GameSession session, byte[] body)
    {
        if (body.Length != 1 || session.Selected == null) return;
        byte state = body[0];
        await _tradeGate.WaitAsync();
        try
        {
            if (!_tradeByChar.TryGetValue(session.Selected.Id, out var trade))
            {
                await SendAsync(stream, session, 1, 24, Packets.Fail(20), "trade-state-missing");
                return;
            }
            var peer = TradePeer(trade, session.Selected.Id);
            if (state == 2)
            {
                await CancelTradeCoreAsync(trade, "state-cancel");
                await SendAsync(stream, session, 1, 24, new byte[] { 1 }, "trade-state-cancel24");
                return;
            }
            if (peer == null || peer.Selected == null || !trade.Accepted || !TradePairLive(session, peer, trade))
            {
                await CancelTradeCoreAsync(trade, "state-stale");
                await SendAsync(stream, session, 1, 24, Packets.Fail(20), "trade-state-stale");
                return;
            }
            if (state is not (1 or 3 or 5))
            {
                await SendAsync(stream, session, 1, 24, Packets.Fail(20), "trade-state-invalid");
                return;
            }
            bool initiator = session.Selected.Id == trade.InitiatorChar;
            byte ownStage = initiator ? trade.InitiatorStage : trade.TargetStage;
            byte otherStage = initiator ? trade.TargetStage : trade.InitiatorStage;
            if (state == 3)
            {
                if (ownStage == 3)
                {
                    await SendAsync(stream, session, 1, 24, new byte[] { 1 }, "trade-state-replay24");
                    return;
                }
                if (initiator) trade.InitiatorStage = 3; else trade.TargetStage = 3;
                trade.ExpiresAt = TradeNow() + TradeLifetimeSeconds;
                await SendAsync(stream, session, 1, 24, new byte[] { 1 }, "trade-state3-24");
                if (otherStage == 3) await CompleteTradeCoreAsync(trade);
                return;
            }
            if (ownStage == state)
            {
                await SendAsync(stream, session, 1, 24, new byte[] { 1 }, "trade-state-replay24");
                return;
            }
            if (initiator) trade.InitiatorStage = state; else trade.TargetStage = state;
            trade.ExpiresAt = TradeNow() + TradeLifetimeSeconds;
            await SendAsync(stream, session, 1, 24, new byte[] { 1 }, "trade-state-ack24");
            var notice = new byte[3];
            BinaryPrimitives.WriteUInt16LittleEndian(notice, (ushort)session.Selected.Id);
            notice[2] = state;
            await SendToSessionAsync(session, 0, 17, notice, "trade-state17-self");
            await SendToSessionAsync(peer, 0, 17, notice, "trade-state17-peer");
            if (state == 5 && (initiator ? trade.TargetStage : trade.InitiatorStage) == 5)
            {
                await SendToSessionAsync(session, 0, 642, Array.Empty<byte>(), "trade-reg642-self");
                await SendToSessionAsync(peer, 0, 642, Array.Empty<byte>(), "trade-reg642-peer");
            }
            _log.Write($"DIAG player-trade-state char={session.Selected.Id} state={state} a={trade.InitiatorChar} b={trade.TargetChar}");
        }
        finally { _tradeGate.Release(); }
    }

    private static bool TradeRemoveOffers(List<(int Slot, long ItemId, long Count)> inventory, List<TradeOfferItem> offers, List<int> removedSlots)
    {
        foreach (var offer in offers)
        {
            int index = inventory.FindIndex(x => x.Slot == offer.SourceSlot && x.ItemId == offer.ItemId);
            if (index < 0 || inventory[index].Count < offer.Count) return false;
            long left = inventory[index].Count - offer.Count;
            if (left <= 0)
            {
                removedSlots.Add(offer.SourceSlot);
                inventory.RemoveAt(index);
            }
            else inventory[index] = (inventory[index].Slot, inventory[index].ItemId, left);
        }
        return true;
    }

    private static bool TradePlaceReceived(List<(int Slot, long ItemId, long Count)> inventory, List<TradeOfferItem> offers,
        List<(ushort TradeSlot, ushort DestSlot)> mapping, List<(int SourceSlot, int DestSlot)> copies)
    {
        foreach (var offer in offers)
        {
            int dest = -1;
            for (int slot = 3; slot <= 344; slot++)
            {
                if (inventory.Any(x => x.Slot == slot)) continue;
                dest = slot;
                break;
            }
            if (dest < 0) return false;
            inventory.Add((dest, offer.ItemId, offer.Count));
            mapping.Add((offer.TradeSlot, (ushort)dest));
            copies.Add((offer.SourceSlot, dest));
        }
        return true;
    }

    private async Task CompleteTradeCoreAsync(PlayerTrade trade)
    {
        var first = LivePlayer(trade.InitiatorChar);
        var second = LivePlayer(trade.TargetChar);
        if (first?.Selected == null || second?.Selected == null)
        {
            await CancelTradeCoreAsync(trade, "complete-peer-missing");
            return;
        }
        var rowA = first.Selected;
        var rowB = second.Selected;
        int goldA = CharStore.GetGold(rowA);
        int goldB = CharStore.GetGold(rowB);
        if (trade.InitiatorGold > goldA || trade.TargetGold > goldB)
        {
            await CancelTradeCoreAsync(trade, "complete-gold");
            return;
        }
        var invA = CharStore.GetInventory(rowA);
        var invB = CharStore.GetInventory(rowB);
        var removedA = new List<int>();
        var removedB = new List<int>();
        if (!TradeRemoveOffers(invA, trade.InitiatorOffers, removedA) ||
            !TradeRemoveOffers(invB, trade.TargetOffers, removedB))
        {
            await CancelTradeCoreAsync(trade, "complete-offer-changed");
            return;
        }
        var mapA = new List<(ushort TradeSlot, ushort DestSlot)>();
        var mapB = new List<(ushort TradeSlot, ushort DestSlot)>();
        var copyA = new List<(int SourceSlot, int DestSlot)>();
        var copyB = new List<(int SourceSlot, int DestSlot)>();
        // A receives B's offers; B receives A's offers.
        if (!TradePlaceReceived(invA, trade.TargetOffers, mapA, copyA) ||
            !TradePlaceReceived(invB, trade.InitiatorOffers, mapB, copyB))
        {
            await CancelTradeCoreAsync(trade, "complete-bag-full");
            return;
        }
        long nextGoldA = (long)goldA - trade.InitiatorGold + trade.TargetGold;
        long nextGoldB = (long)goldB - trade.TargetGold + trade.InitiatorGold;
        if (nextGoldA < 0 || nextGoldB < 0 || nextGoldA > int.MaxValue || nextGoldB > int.MaxValue)
        {
            await CancelTradeCoreAsync(trade, "complete-gold-overflow");
            return;
        }
        string stateA = CharStore.BuildPlayerTradeState(rowA, rowB, invA, (int)nextGoldA, removedA, copyA);
        string stateB = CharStore.BuildPlayerTradeState(rowB, rowA, invB, (int)nextGoldB, removedB, copyB);
        var saved = _store.CommitPlayerTrade(rowA, stateA, rowB, stateB);
        if (saved == null)
        {
            await CancelTradeCoreAsync(trade, "complete-persist-failed");
            return;
        }
        RemoveTrade(trade);
        ApplyTicketRow(first, saved.Value.First);
        ApplyTicketRow(second, saved.Value.Second);
        await SendToSessionAsync(first, 1, 24, new byte[] { 1 }, "trade-complete24-a");
        await SendToSessionAsync(first, 0, 18, Packets.TradeComplete18(mapA), "trade-complete18-a");
        await SendTradeInventoryAsync(first);
        await SendToSessionAsync(second, 1, 24, new byte[] { 1 }, "trade-complete24-b");
        await SendToSessionAsync(second, 0, 18, Packets.TradeComplete18(mapB), "trade-complete18-b");
        await SendTradeInventoryAsync(second);
        _log.Write($"DIAG player-trade-complete a={trade.InitiatorChar} b={trade.TargetChar} goldA={nextGoldA} goldB={nextGoldB} offersA={trade.InitiatorOffers.Count} offersB={trade.TargetOffers.Count}");
    }
}
