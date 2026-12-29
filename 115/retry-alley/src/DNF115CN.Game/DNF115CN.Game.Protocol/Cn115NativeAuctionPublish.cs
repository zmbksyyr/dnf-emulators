using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Native C183 adapter for real PVF free-trade stackables and equipment. The existing house
/// performs atomic source CAS/debit plus immutable main-DB escrow and idempotent
/// auction-DB insertion. This adapter never calls the old guessed DTO parser.
/// </summary>
public sealed class Cn115NativeAuctionPublish
{
    private sealed record Preparation(long Account, long Character, InventoryItemRecord Source);
    private sealed class Attempt(byte[] body, string key)
    {
        public byte[] Body { get; } = body;
        public string Key { get; } = key;
        public InventoryItemRecord? Source { get; set; }
        public bool Equipment { get; set; }
        public Cn115AuctionOutcome? Terminal { get; set; }
    }
    private sealed class ConnectionState
    {
        public object Gate { get; } = new();
        public string Nonce { get; } = Guid.NewGuid().ToString("N");
        public Preparation? Prepared { get; set; }
        public Dictionary<(long Account, long Character, long Sequence), Attempt> Attempts { get; } = new();
    }

    private readonly ICharacterStore characters;
    private readonly Cn115Inventory inventory;
    private readonly Cn115AuctionHouse house;
    private readonly ConditionalWeakTable<GameConnectionState, ConnectionState> connections = new();
    private readonly object sweepGate = new();

    public Cn115NativeAuctionPublish(ICharacterStore characters, Cn115Inventory inventory,
        Cn115AuctionStore store, IProtocolLog log, Cn115AuctionOptions? options = null)
    {
        this.characters = characters ?? throw new ArgumentNullException(nameof(characters));
        this.inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(log);
        house = new Cn115AuctionHouse(store, inventory.PersistenceStore, log, options ?? new Cn115AuctionOptions());
    }

    /// <summary>Bind a successfully previewed real source to this connection and owner.</summary>
    public bool Prepare(GameConnectionState connection, long account, long character,
        InventoryItemRecord source, out string reason)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(source);
        ConnectionState state = connections.GetOrCreateValue(connection);
        lock (state.Gate)
        {
            state.Prepared = null;
            if (!TownOwner(connection, account, character, out reason)) return false;
            if (!Cn115NativeAuctionPreview.TryValidateSource(inventory, source, out reason)) return false;
            InventoryItemRecord? current = inventory.PersistenceStore.List(account, character)
                .SingleOrDefault(item => item.Address == source.Address);
            if (current is null || !Same(current, source))
            { reason = "preview source changed before preparation"; return false; }
            state.Prepared = new Preparation(account, character, Copy(source));
            reason = string.Empty;
            return true;
        }
    }

    public Cn115AuctionOutcome Publish(GameConnectionState connection, ushort sequence,
        AuctionPublishRequestCn115 request, out string reason)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(request);
        if (!request.SupportsOrdinaryPublish(out reason))
            return Cn115AuctionOutcome.Fail(Cn115AuctionReject.InvalidRequest);
        long account = connection.Session.AccountId ?? 0;
        long character = connection.Session.SelectedCharacterId ?? 0;
        if (!TownOwner(connection, account, character, out reason))
            return Cn115AuctionOutcome.Fail(Cn115AuctionReject.NotOwner);
        ConnectionState state = connections.GetOrCreateValue(connection);
        lock (state.Gate)
        {
            byte[] canonical = request.CanonicalBody();
            // The dispatcher observes every ordered frame, including non-auction packets.
            // Use that lifetime serial so one complete u16 cycle is a new operation.
            long requestSequence = GameDispatcher.ObserveRequestSequence(connection, sequence);
            var identity = (account, character, requestSequence);
            if (state.Attempts.TryGetValue(identity, out Attempt? previous))
            {
                if (!previous.Body.AsSpan().SequenceEqual(canonical))
                { reason = "C183 sequence reused with a different canonical body"; return Cn115AuctionOutcome.Fail(Cn115AuctionReject.InvalidRequest); }
                // Original source/canonical body must remain unchanged across a
                // partial/full debit. Never resolve the now-changed stack first.
                if (previous.Terminal is not null)
                { reason = "C183 identical request replay"; return previous.Terminal; }
                return Commit(previous, request, account, character, out reason);
            }
            if (state.Attempts.Count >= 4096)
            { reason = "C183 connection request ledger capacity reached"; return Cn115AuctionOutcome.Fail(Cn115AuctionReject.Busy); }
            // Nonce distinguishes even connections with a reused numeric id.
            string key = $"n183:{account}:{character}:{state.Nonce}:{requestSequence}";
            Attempt attempt = new(canonical, key);
            state.Attempts.Add(identity, attempt);
            Preparation? prepared = state.Prepared;
            if (prepared is null || prepared.Account != account || prepared.Character != character
                || prepared.Source.Item != request.ItemId
                || prepared.Source.Address.Space != request.InventorySpace
                || prepared.Source.Address.Slot != request.InventorySlot)
            {
                reason = "C183 has no matching connection-owned C182 source";
                return attempt.Terminal = Cn115AuctionOutcome.Fail(Cn115AuctionReject.InventoryChanged);
            }
            InventoryItemRecord source = prepared.Source;
            if (!Cn115NativeAuctionPreview.TryValidateSource(inventory, source, out reason))
            {
                return attempt.Terminal = Cn115AuctionOutcome.Fail(Cn115AuctionReject.InvalidRequest);
            }
            bool equipment = inventory.Equipment(source.Item) is not null;
            // Equipment scalar6 is quality; the house removes its entire real
            // instance and escrows all bytes instead of subtracting from it.
            uint available = equipment ? 1 : BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
            if (request.Quantity > available)
            {
                reason = "C183 exceeds the prepared actual item quantity";
                return attempt.Terminal = Cn115AuctionOutcome.Fail(Cn115AuctionReject.InvalidRequest);
            }
            attempt.Source = Copy(source);
            attempt.Equipment = equipment;
            // Keep preparation for an identical retry; any later new sequence
            // must still satisfy the immutable source CAS in the house.
            return Commit(attempt, request, account, character, out reason);
        }
    }

    private Cn115AuctionOutcome Commit(Attempt attempt, AuctionPublishRequestCn115 request,
        long account, long character, out string reason)
    {
        if (attempt.Source is null)
        { reason = "missing C183 original source"; return Cn115AuctionOutcome.Fail(Cn115AuctionReject.InventoryChanged); }
        Cn115AuctionOutcome outcome = house.Publish(account, character, attempt.Source,
            request.Quantity, request.UnitPrice, attempt.Key, attempt.Body, checked(request.DurationHours * 3600), equipment: attempt.Equipment);
        if (outcome.Ok || outcome.Reject is not (Cn115AuctionReject.Busy or Cn115AuctionReject.Unavailable))
            attempt.Terminal = outcome;
        reason = outcome.Ok ? $"durable C183 listing={outcome.ListingId} quantity={outcome.Quantity}"
            : $"C183 publish outcome={outcome.Reject}; original request binding retained";
        return outcome;
    }

    /// <summary>Call periodically from the native handler heartbeat; no legacy worker is assumed.</summary>
    public int Sweep()
    {
        // Native buying remains gated. Do not let the maintenance timer execute
        // legacy purchase journals through an otherwise read/list-only surface.
        lock (sweepGate) return house.ExpireDue(recoverPurchases: false);
    }

    private bool TownOwner(GameConnectionState connection, long account, long character, out string reason)
    {
        reason = "C183 requires a real selected owner in town";
        if (!Cn115NativeAuctionTown.IsOwner(connection, characters, account, character)) return false;
        reason = string.Empty;
        return true;
    }

    private static InventoryItemRecord Copy(InventoryItemRecord item) => item with
    {
        State = item.State.ToArray(), Sockets = item.Sockets.ToArray(),
        Auxiliary = item.Auxiliary.ToArray(), Fusion = item.Fusion?.ToArray()
    };

    private static bool Same(InventoryItemRecord left, InventoryItemRecord right) =>
        left.Instance == right.Instance && left.Item == right.Item && left.Address == right.Address
        && left.AvatarSuffix == right.AvatarSuffix && left.State.AsSpan().SequenceEqual(right.State)
        && left.Sockets.AsSpan().SequenceEqual(right.Sockets) && left.Auxiliary.AsSpan().SequenceEqual(right.Auxiliary)
        && (left.Fusion ?? Array.Empty<byte>()).AsSpan().SequenceEqual(right.Fusion ?? Array.Empty<byte>());
}
