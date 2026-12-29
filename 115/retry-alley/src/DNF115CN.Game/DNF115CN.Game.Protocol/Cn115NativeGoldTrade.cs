using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Exact selector1 C182 preparation / C183 sell / C185 buy, over existing durable gold journals.</summary>
public sealed class Cn115NativeGoldTrade
{
    private sealed record Preparation(long Account, long Character, uint Package, long Gold);
    private sealed class Attempt(byte[] body, string key)
    {
        public byte[] Body { get; } = body;
        public string Key { get; } = key;
        public long Gold { get; set; }
        public Cn115AuctionOutcome? Terminal { get; set; }
    }
    private sealed class ConnectionState
    {
        public object Gate { get; } = new();
        public string Nonce { get; } = Guid.NewGuid().ToString("N");
        public Preparation? Prepared { get; set; }
        public Dictionary<(long Account, long Character, ushort Opcode, long Sequence), Attempt> Attempts { get; } = new();
    }

    private readonly ICharacterStore characters;
    private readonly Cn115Inventory inventory;
    private readonly Cn115AuctionStore store;
    private readonly Cn115GoldConsignment day24;
    private readonly Cn115GoldConsignment day48;
    private readonly IProtocolLog log;
    private readonly ConditionalWeakTable<GameConnectionState, ConnectionState> connections = new();
    private readonly object recoveryGate = new();
    private long sellAfterCreated, buyAfterCreated;
    private string? sellAfterKey, buyAfterKey;
    private long expiryAfterOrder;

    // Registration constructs both engines over the identical store, inventory and
    // recoverable paid-cash ledger; only their immutable OrderSeconds differs.
    public Cn115NativeGoldTrade(ICharacterStore characters, Cn115Inventory inventory,
        Cn115AuctionStore store, Cn115GoldConsignment day24, Cn115GoldConsignment day48, IProtocolLog log)
    {
        this.characters = characters ?? throw new ArgumentNullException(nameof(characters));
        this.inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.day24 = day24 ?? throw new ArgumentNullException(nameof(day24));
        this.day48 = day48 ?? throw new ArgumentNullException(nameof(day48));
        this.log = log ?? throw new ArgumentNullException(nameof(log));
        if (day24.Options.OrderSeconds != 86400 || day48.Options.OrderSeconds != 172800)
            throw new ArgumentException("Native gold engines require exact 24/48 hour lifetimes");
    }

    public bool Prepare(GameConnectionState connection, ReadOnlySpan<byte> body, out byte[] response, out string reason)
    {
        ArgumentNullException.ThrowIfNull(connection);
        response = Cn115NativeGoldReadService.Failure();
        ConnectionState state = connections.GetOrCreateValue(connection);
        lock (state.Gate)
        {
            state.Prepared = null;
            // The pinned sender writes six bytes; native serializer208d4f0
            // zero-fills to its slot0 wrapper's16-byte size (getter8a94730),
            // not the host XTEA primitive's8-byte block size. Keep the existing
            // canonical6/8 forms without accepting arbitrary extra blocks.
            bool geometry = Geometry(body, 6, 8)
                || (body.Length == 16 && body[6..].IndexOfAnyExcept((byte)0) < 0);
            if (!geometry || body[0] != 1 || body[5] != 0)
            { reason = "invalid gold C182 geometry or fixed fields"; return false; }
            long account = connection.Session.AccountId ?? 0, character = connection.Session.SelectedCharacterId ?? 0;
            if (!TownOwner(connection, account, character))
            { reason = "gold preparation requires a real selected town owner"; return false; }
            uint package = BinaryPrimitives.ReadUInt32LittleEndian(body[1..]);
            if (!TryPackage(package, out long gold, out reason)) return false;
            state.Prepared = new Preparation(account, character, package, gold);
            response = BuildPreparationSuccess();
            reason = $"gold prepared package={package} gold={gold}; no reference quotation";
            return true;
        }
    }

    /// <summary>Full exact callback body, including the dispatcher success envelope.</summary>
    public static byte[] BuildPreparationSuccess()
    {
        byte[] body = new byte[70];
        body[0] = 1;
        body[1] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(2), -1);
        // Native14357dd00 ignores the shared vectors and ancillary scalars.
        // Explicit policy: no quotation history and all shared optional modes
        // disabled. -1 (not0) clears the edit, sets baseline0 and enables input.
        return body;
    }

    public Cn115AuctionOutcome Execute(GameConnectionState connection, ushort opcode, ushort sequence,
        ReadOnlySpan<byte> body, out string reason)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!TryCanonical(opcode, body, out byte[] canonical, out uint package, out int price,
            out long orderId, out int hours))
        { reason = "invalid gold C183/C185 geometry or fixed fields"; return Cn115AuctionOutcome.Fail(Cn115AuctionReject.InvalidRequest); }
        long account = connection.Session.AccountId ?? 0, character = connection.Session.SelectedCharacterId ?? 0;
        if (!TownOwner(connection, account, character))
        { reason = "gold trade requires a real selected town owner"; return Cn115AuctionOutcome.Fail(Cn115AuctionReject.NotOwner); }
        ConnectionState state = connections.GetOrCreateValue(connection);
        lock (state.Gate)
        {
            // The dispatcher observes every ordered frame, including non-auction packets.
            // Use that lifetime serial so one complete u16 cycle is a new operation.
            long requestSequence = GameDispatcher.ObserveRequestSequence(connection, sequence);
            var identity = (account, character, opcode, requestSequence);
            if (state.Attempts.TryGetValue(identity, out Attempt? previous))
            {
                if (!previous.Body.AsSpan().SequenceEqual(canonical))
                { reason = "gold sequence reused with a different canonical body"; return Cn115AuctionOutcome.Fail(Cn115AuctionReject.InvalidRequest); }
                if (previous.Terminal is not null)
                { reason = "identical native gold replay"; return previous.Terminal; }
                // Never require fresh preparation/current PVF after a possible debit.
                return Commit(previous, opcode, account, character, orderId, price, hours, out reason);
            }
            if (state.Attempts.Count >= 4096)
            { reason = "gold connection request ledger capacity reached"; return Cn115AuctionOutcome.Fail(Cn115AuctionReject.Busy); }
            Attempt attempt = new(canonical, $"n{opcode}g:{account}:{character}:{state.Nonce}:{requestSequence}");
            state.Attempts.Add(identity, attempt);
            if (opcode == 183)
            {
                Preparation? prepared = state.Prepared;
                state.Prepared = null;
                if (prepared is null || prepared.Account != account || prepared.Character != character || prepared.Package != package)
                { reason = "gold C183 has no matching connection-owned C182"; return attempt.Terminal = Cn115AuctionOutcome.Fail(Cn115AuctionReject.InventoryChanged); }
                if (!TryPackage(package, out long gold, out reason) || gold != prepared.Gold)
                    return attempt.Terminal = Cn115AuctionOutcome.Fail(Cn115AuctionReject.InvalidRequest);
                attempt.Gold = gold;
            }
            else
            {
                if (!TryPackage(package, out long gold, out reason))
                    return attempt.Terminal = Cn115AuctionOutcome.Fail(Cn115AuctionReject.InvalidRequest);
                Cn115GoldOrder? order = store.FindGoldOrder(orderId);
                if (order is null)
                { reason = "gold order does not exist"; return attempt.Terminal = Cn115AuctionOutcome.Fail(Cn115AuctionReject.ListingMissing); }
                if (order.Gold != gold || order.Price != price)
                { reason = "gold package or price differs from authoritative order"; return attempt.Terminal = Cn115AuctionOutcome.Fail(Cn115AuctionReject.InvalidRequest); }
                attempt.Gold = gold;
            }
            return Commit(attempt, opcode, account, character, orderId, price, hours, out reason);
        }
    }

    private Cn115AuctionOutcome Commit(Attempt attempt, ushort opcode, long account, long character,
        long orderId, int price, int hours, out string reason)
    {
        // An earlier authority read can throw before admission completed. Such
        // an attempt is never resumed directly into a financial mutation.
        if (attempt.Gold <= 0)
        { reason = "native gold authority admission did not complete"; return attempt.Terminal = Cn115AuctionOutcome.Fail(Cn115AuctionReject.InvalidRequest); }
        Cn115AuctionOutcome result = opcode == 183
            ? (hours == 48 ? day48 : day24).Sell(account, character, attempt.Gold, price, attempt.Key)
            : day24.Buy(account, character, orderId, attempt.Key);
        if (result.Ok || result.Reject is not (Cn115AuctionReject.Busy or Cn115AuctionReject.Unavailable or Cn115AuctionReject.MailboxFull))
            attempt.Terminal = result;
        reason = $"native gold C{opcode} order={result.ListingId} outcome={result.Reject}";
        return result;
    }

    /// <summary>Only this adapter's persisted operation prefixes; never the broad legacy worker.</summary>
    public int Recover(int limit = 50)
    {
        lock (recoveryGate)
        {
            int completed = 0;
            var sells = store.PendingNativeGoldSellsAfter(limit, sellAfterCreated, sellAfterKey);
            if (sells.Count == 0 && sellAfterKey is not null)
            { sellAfterCreated = 0; sellAfterKey = null; sells = store.PendingNativeGoldSellsAfter(limit, 0, null); }
            foreach (Cn115GoldSell sale in sells)
            {
                sellAfterCreated = sale.Created;
                sellAfterKey = sale.Key;
                try { if (day24.Sell(sale.Account, sale.Character, sale.Gold, sale.Price, sale.Key).Ok) completed++; }
                catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidDataException)
                { log.Write(ProtocolLogLevel.Warn, "AUCTION-NATIVE", $"native gold sale retained: {sale.Id} {ex.GetType().Name}", null); }
            }
            var buys = store.PendingNativeGoldPurchasesAfter(limit, buyAfterCreated, buyAfterKey);
            if (buys.Count == 0 && buyAfterKey is not null)
            { buyAfterCreated = 0; buyAfterKey = null; buys = store.PendingNativeGoldPurchasesAfter(limit, 0, null); }
            foreach (Cn115GoldPurchase purchase in buys)
            {
                buyAfterCreated = purchase.Created;
                buyAfterKey = purchase.Key;
                try { if (day24.Buy(purchase.Account, purchase.Character, purchase.OrderId, purchase.Key).Ok) completed++; }
                catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidDataException)
                { log.Write(ProtocolLogLevel.Warn, "AUCTION-NATIVE", $"native gold purchase retained: {purchase.Id} {ex.GetType().Name}", null); }
            }
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var expired = store.NativeGoldOrdersDueAfter(now, limit, expiryAfterOrder);
            if (expired.Count == 0 && expiryAfterOrder != 0)
            { expiryAfterOrder = 0; expired = store.NativeGoldOrdersDueAfter(now, limit, 0); }
            foreach (Cn115GoldOrder order in expired)
            {
                expiryAfterOrder = order.OrderId;
                try { if (day24.ExpireNativeGoldOrder(order.SellerAccount, order.SellerCharacter, order.OrderId).Ok) completed++; }
                catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidDataException)
                { log.Write(ProtocolLogLevel.Warn, "AUCTION-NATIVE", $"native gold expiry retained: {order.OrderId} {ex.GetType().Name}", null); }
            }
            return completed;
        }
    }

    private bool TryPackage(uint package, out long gold, out string reason)
    {
        reason = "unsupported real PVF gold package";
        gold = 0;
        if (!Cn115NativeGoldReadService.TryGetGoldAmount(package, out gold)
            || inventory.Equipment(package) is not null || inventory.Stackable(package) is not { } content) return false;
        try
        {
            if (PvfStackableInventoryRules.Read(content).Type != "[material]") return false;
        }
        catch (InvalidDataException ex) { reason = ex.Message; return false; }
        reason = string.Empty;
        return true;
    }

    private bool TownOwner(GameConnectionState connection, long account, long character) =>
        Cn115NativeAuctionTown.IsOwner(connection, characters, account, character);

    private static bool Geometry(ReadOnlySpan<byte> body, int raw, int padded) =>
        (body.Length == raw || body.Length == padded) && body[raw..].IndexOfAnyExcept((byte)0) < 0;

    private static bool TryCanonical(ushort opcode, ReadOnlySpan<byte> body, out byte[] canonical,
        out uint package, out int price, out long orderId, out int hours)
    {
        canonical = Array.Empty<byte>(); package = 0; price = 0; orderId = 0; hours = 0;
        int raw = opcode switch { 183 => 28, 185 => 17, _ => 0 };
        if (raw == 0 || !Geometry(body, raw, 32) || body[0] != 1) return false;
        if (opcode == 183)
        {
            package = BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
            price = BinaryPrimitives.ReadInt32LittleEndian(body[16..]);
            uint duration = BinaryPrimitives.ReadUInt32LittleEndian(body[24..]);
            if (body[1] != 0 || BinaryPrimitives.ReadUInt16LittleEndian(body[2..]) != 0
                || BinaryPrimitives.ReadUInt32LittleEndian(body[8..]) != 1
                || BinaryPrimitives.ReadInt32LittleEndian(body[12..]) != -1
                || BinaryPrimitives.ReadUInt32LittleEndian(body[20..]) != 0 || duration is not (24 or 48)) return false;
            hours = (int)duration;
        }
        else
        {
            price = BinaryPrimitives.ReadInt32LittleEndian(body[1..]);
            ulong key = BinaryPrimitives.ReadUInt64LittleEndian(body[5..]);
            package = BinaryPrimitives.ReadUInt32LittleEndian(body[13..]);
            if (key == 0 || key > long.MaxValue) return false;
            orderId = (long)key;
        }
        if (price <= 0 || package is 0 or uint.MaxValue) return false;
        canonical = body[..raw].ToArray();
        return true;
    }
}

// A narrow wrapper in this owned source file reuses the existing durable return
// engine without invoking ExpireDue (which also recovers every legacy journal).
public sealed partial class Cn115GoldConsignment
{
    public Cn115AuctionOutcome ExpireNativeGoldOrder(long account, long character, long orderId)
        => ReturnGold(account, character, orderId, Cn115AuctionStatus.Expired);
}
