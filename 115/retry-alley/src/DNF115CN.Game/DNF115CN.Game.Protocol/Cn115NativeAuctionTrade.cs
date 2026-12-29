using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Exact selector0 C184 cancellation and C185 whole-listing buyout.</summary>
public sealed class Cn115NativeAuctionTrade
{
    private sealed class Attempt(byte[] body, string key)
    {
        public byte[] Body { get; } = body;
        public string Key { get; } = key;
        public Cn115AuctionOutcome? Terminal { get; set; }
    }

    private sealed class ConnectionState
    {
        public object Gate { get; } = new();
        public string Nonce { get; } = Guid.NewGuid().ToString("N");
        public Dictionary<(long Account, long Character, ushort Opcode, long Sequence), Attempt> Attempts { get; } = new();
    }

    private readonly ICharacterStore characters;
    private readonly Cn115Inventory inventory;
    private readonly Cn115AuctionStore store;
    private readonly Cn115AuctionHouse house;
    private readonly IProtocolLog log;
    private readonly ConditionalWeakTable<GameConnectionState, ConnectionState> connections = new();
    private readonly object recoveryGate = new();
    private object? recoveryAfterCreated;
    private long recoveryAfterListing;

    public Cn115NativeAuctionTrade(ICharacterStore characters, Cn115Inventory inventory,
        Cn115AuctionStore store, IProtocolLog log, Cn115AuctionOptions? options = null)
    {
        this.characters = characters ?? throw new ArgumentNullException(nameof(characters));
        this.inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.log = log ?? throw new ArgumentNullException(nameof(log));
        house = new Cn115AuctionHouse(store, inventory.PersistenceStore, log, options ?? new Cn115AuctionOptions());
    }

    public Cn115AuctionOutcome Execute(GameConnectionState connection, ushort opcode, ushort sequence,
        ReadOnlySpan<byte> body, out string reason)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!TryCanonical(opcode, body, out byte[] canonical, out long listingId, out int price, out uint itemId))
        { reason = "invalid ordinary C184/C185 geometry or values"; return Cn115AuctionOutcome.Fail(Cn115AuctionReject.InvalidRequest); }
        long account = connection.Session.AccountId ?? 0, character = connection.Session.SelectedCharacterId ?? 0;
        if (!TownOwner(connection, account, character))
        { reason = "ordinary trade requires a real selected town owner"; return Cn115AuctionOutcome.Fail(Cn115AuctionReject.NotOwner); }
        ConnectionState state = connections.GetOrCreateValue(connection);
        lock (state.Gate)
        {
            // The dispatcher observes every ordered frame, including non-auction packets.
            // Use that lifetime serial so one complete u16 cycle is a new operation.
            long requestSequence = GameDispatcher.ObserveRequestSequence(connection, sequence);
            var identity = (account, character, opcode, requestSequence);
            if (state.Attempts.TryGetValue(identity, out Attempt? prior))
            {
                if (!prior.Body.AsSpan().SequenceEqual(canonical))
                { reason = "ordinary trade sequence reused with different canonical body"; return Cn115AuctionOutcome.Fail(Cn115AuctionReject.InvalidRequest); }
                if (prior.Terminal is not null)
                { reason = "identical ordinary trade replay"; return prior.Terminal; }
                return Commit(prior, opcode, account, character, listingId, price, itemId, out reason);
            }
            if (state.Attempts.Count >= 4096)
            { reason = "ordinary trade connection ledger capacity reached"; return Cn115AuctionOutcome.Fail(Cn115AuctionReject.Busy); }
            Attempt attempt = new(canonical, $"n{opcode}:{account}:{character}:{state.Nonce}:{requestSequence}");
            state.Attempts.Add(identity, attempt);
            return Commit(attempt, opcode, account, character, listingId, price, itemId, out reason);
        }
    }

    private Cn115AuctionOutcome Commit(Attempt attempt, ushort opcode, long account, long character,
        long listingId, int price, uint itemId, out string reason)
    {
        Cn115AuctionListing? listing = store.FindListing(listingId);
        if (listing is null)
        { reason = "ordinary listing does not exist"; return attempt.Terminal = Cn115AuctionOutcome.Fail(Cn115AuctionReject.ListingMissing); }
        if (opcode == 184)
        {
            // Existing House checks exact seller ownership and keeps a durable,
            // idempotent return journal. Never require a current PVF rule to return
            // an already-owned escrow instance after content changes.
            Cn115AuctionOutcome cancel = house.Cancel(account, character, listingId);
            reason = $"ordinary cancel listing={listingId} outcome={cancel.Reject}";
            if (cancel.Ok || cancel.Reject is not (Cn115AuctionReject.Busy or Cn115AuctionReject.Unavailable or Cn115AuctionReject.MailboxFull))
                attempt.Terminal = cancel;
            return cancel;
        }
        // Both real C185 senders write itemId from common24 and amount before
        // key. Only an exact current whole-listing buyout is admitted; an amount
        // from the alternative bidding UI is never treated as server authority.
        if (listing.ItemId != itemId || listing.TotalPrice != price || price <= 0)
        { reason = "ordinary C185 item or buyout differs from authoritative listing"; return attempt.Terminal = Cn115AuctionOutcome.Fail(Cn115AuctionReject.InvalidRequest); }
        if (!SupportedListing(listing, out reason))
            return attempt.Terminal = Cn115AuctionOutcome.Fail(Cn115AuctionReject.InvalidRequest);
        Cn115AuctionOutcome result = house.Buy(account, character, listingId, attempt.Key, attempt.Body);
        reason = $"ordinary buyout listing={listingId} item={itemId} total={price} outcome={result.Reject}";
        if (result.Ok || result.Reject is not (Cn115AuctionReject.Busy or Cn115AuctionReject.Unavailable))
            attempt.Terminal = result;
        return result;
    }

    /// <summary>Recover this adapter's durable purchases only; legacy journals remain gated.</summary>
    public int RecoverPurchases(int limit = 50)
    {
        lock (recoveryGate)
        {
            int handled = 0;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var pending = store.PendingNativePurchaseRecoveryPage(now, limit, recoveryAfterCreated, recoveryAfterListing);
            if (pending.Count == 0 && recoveryAfterListing != 0)
            {
                recoveryAfterCreated = null;
                recoveryAfterListing = 0;
                pending = store.PendingNativePurchaseRecoveryPage(now, limit, null, 0);
            }
            foreach (Cn115NativePurchaseRecoveryRow row in pending)
            {
                // Advance even on a retained failure. The next exhausted page wraps
                // back to it; concurrent calls on this adapter share the same gate.
                recoveryAfterCreated = row.CreatedAt;
                recoveryAfterListing = row.ListingId;
                if (row.Purchase is not Cn115AuctionPurchase purchase)
                {
                    RecoveryLog(ProtocolLogLevel.Warn, row.OperationKey, row.ListingId, $"journal decode failed {row.DecodeError}; journal retained");
                    continue;
                }
                try
                {
                    Cn115AuctionListing? listing = store.FindListing(purchase.ListingId);
                    if (listing is null || listing.TotalPrice <= 0 || listing.TotalPrice > int.MaxValue)
                    {
                        RecoveryLog(ProtocolLogLevel.Error, purchase.OperationKey, purchase.ListingId, "invalid listing; journal retained");
                        continue;
                    }
                    byte[] canonical = new byte[17];
                    BinaryPrimitives.WriteInt32LittleEndian(canonical.AsSpan(1), (int)listing.TotalPrice);
                    BinaryPrimitives.WriteUInt64LittleEndian(canonical.AsSpan(5), (ulong)listing.ListingId);
                    BinaryPrimitives.WriteUInt32LittleEndian(canonical.AsSpan(13), listing.ItemId);
                    // House verifies the durable fingerprint and completes from frozen
                    // escrow through the existing main-DB atomic debit/mail operation.
                    Cn115AuctionOutcome result = house.Buy(purchase.BuyerAccount, purchase.BuyerCharacter,
                        listing.ListingId, purchase.OperationKey[4..], canonical);
                    if (result.Ok) handled++;
                    else RecoveryLog(ProtocolLogLevel.Warn, purchase.OperationKey, purchase.ListingId, $"outcome={result.Reject}; durable outcome remains authoritative");
                }
                catch (Exception ex)
                {
                    RecoveryLog(ProtocolLogLevel.Warn, purchase.OperationKey, purchase.ListingId, $"{ex.GetType().Name}: {ex.Message}; durable state preserved for retry");
                }
            }
            return handled;
        }
    }

    private void RecoveryLog(ProtocolLogLevel level, string operationKey, long listingId, string reason)
    {
        try { log.Write(level, "AUCTION-NATIVE", $"native purchase recovery operation={operationKey} listing={listingId}: {reason}", null); }
        catch { /* A diagnostic sink must not block the remaining durable orders. */ }
    }

    private bool SupportedListing(Cn115AuctionListing listing, out string reason)
    {
        var source = new InventoryItemRecord(listing.InstanceId, listing.ItemId, new ItemAddress(0, 0),
            listing.State, listing.Sockets, listing.Auxiliary) { Fusion = listing.Fusion, AvatarSuffix = listing.AvatarSuffix };
        if (!Cn115NativeAuctionPreview.TryValidateSource(inventory, source, out reason)) return false;
        bool equipment = inventory.Equipment(listing.ItemId) is not null;
        if (listing.Quantity != source.Quantity(equipment))
        { reason = "ordinary listing quantity differs from real PVF instance state"; return false; }
        reason = string.Empty;
        return true;
    }

    private bool TownOwner(GameConnectionState connection, long account, long character) =>
        Cn115NativeAuctionTown.IsOwner(connection, characters, account, character);

    private static bool TryCanonical(ushort opcode, ReadOnlySpan<byte> body,
        out byte[] canonical, out long listingId, out int price, out uint itemId)
    {
        canonical = Array.Empty<byte>(); listingId = 0; price = 0; itemId = 0;
        int rawLength = opcode switch { 184 => 9, 185 => 17, _ => 0 };
        int paddedLength = opcode == 184 ? 16 : 32;
        if (rawLength == 0 || (body.Length != rawLength && body.Length != paddedLength)
            || body[0] != 0 || body[rawLength..].IndexOfAnyExcept((byte)0) >= 0) return false;
        ulong key = BinaryPrimitives.ReadUInt64LittleEndian(body[(opcode == 184 ? 1 : 5)..]);
        if (key == 0 || key > long.MaxValue) return false;
        if (opcode == 185)
        {
            price = BinaryPrimitives.ReadInt32LittleEndian(body[1..]);
            itemId = BinaryPrimitives.ReadUInt32LittleEndian(body[13..]);
            if (price <= 0 || itemId is 0 or uint.MaxValue) return false;
        }
        listingId = (long)key;
        canonical = body[..rawLength].ToArray();
        return true;
    }
}
