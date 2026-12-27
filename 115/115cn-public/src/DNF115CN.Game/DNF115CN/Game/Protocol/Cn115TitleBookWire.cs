using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public enum Cn115TitleReplyShape110
{
    Echo4,
    Record,
    Live110
}

public sealed record Cn115TitleMoveRequest110(ushort Op, int Space, int Slot, int Owner, int Category, int Index);

public static class Cn115TitleBookWire
{
    public const byte CategoryWire = 1;

    public const byte SyncCategory = 0;

    public const ushort IntoBookOp = 404;

    public const ushort OutOfBookOp = 405;

    public const ushort BatchSyncOp = 344;

    public const ushort EntrySyncOp = 346;

    public const int MinimumBodyBytes = 20;

    public const int MaxCategory = 4;

    public const int BatchEntryStride = 35;

    public const byte BatchEntryStateFlag = 4;

    public const ushort AnimationOp = 560;

    private sealed class LoginSyncMarker
    {
        public long CharacterId;

        public bool Synced;
    }

    private static readonly ConditionalWeakTable<GameConnectionState, LoginSyncMarker> LoginSyncState = new();

    public static byte[] OpenBody(GameConnectionState connection, ushort opcode, ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 13)
        {
            throw new InvalidDataException("Frame shorter than the CN115 header");
        }
        byte[]? keys = connection.Cn115KeyMaterial;
        if (keys == null || keys.Length != 334)
        {
            throw new InvalidDataException("Session key material is not the CN115 334-byte form");
        }
        return Cn115PacketCipher.Transform(keys, opcode, frame.Slice(13), encrypt: false);
    }

    public static Cn115TitleMoveRequest110 ParseMoveRequest(ReadOnlySpan<byte> body, ushort op)
    {
        if (body.Length < MinimumBodyBytes)
        {
            throw new InvalidDataException($"title wire-110 body is {body.Length}B, needs >= {MinimumBodyBytes}B (5 x i32)");
        }
        return new Cn115TitleMoveRequest110(
            op,
            BinaryPrimitives.ReadInt32LittleEndian(body.Slice(0, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(body.Slice(8, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(body.Slice(12, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(body.Slice(16, 4)));
    }

    public static string? ValidateMoveRequest(Cn115TitleMoveRequest110 request)
    {
        if (request.Op is not (IntoBookOp or OutOfBookOp))
        {
            return $"op {request.Op} is not 404/405";
        }
        if (request.Space is not (0 or 3))
        {
            return $"space={request.Space} not in {{0,3}}";
        }
        if (request.Slot is < 0 or > Cn115TitleWire110Store.MaxSlot)
        {
            return $"slot={request.Slot} outside 0..{Cn115TitleWire110Store.MaxSlot}";
        }
        if (request.Space == 0 && request.Slot < 9)
        {
            return $"bag slot={request.Slot} < 9";
        }
        if (request.Op == IntoBookOp && request.Space == 0 && request.Slot > 88)
        {
            return $"bag slot={request.Slot} > max expanded bag slot 88";
        }
        if (request.Space == 3 && request.Slot != 13)
        {
            return $"equip space slot={request.Slot} must be 13";
        }
        if (request.Category is < 0 or > MaxCategory)
        {
            return $"category={request.Category} outside 0..{MaxCategory}";
        }
        if (Cn115TitleWire110Store.BookSlot(request.Category, request.Index) < 0)
        {
            return $"index={request.Index} produces invalid book slot";
        }
        return null;
    }

    public static string? ValidateOwner(int owner, long character, int itemId)
    {
        if (owner != 0 && owner != character && (itemId <= 0 || owner != itemId))
        {
            return $"owner={owner} is neither character ({character}) nor item ({itemId})";
        }
        return null;
    }

    public static byte[] BuildPlacementReply(int displaySlot, int category, int index, int container = 0)
    {
        byte[] body = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0, 4), container);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4, 4), displaySlot);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8, 4), category);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(12, 4), index);
        return body;
    }

    public static byte[] BuildLive110Reply(int space, int slot, int category, int index)
    {
        byte[] body = new byte[17];
        body[0] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1, 4), space);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(5, 4), slot);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(9, 4), category);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(13, 4), index);
        return body;
    }

    public static byte[] BuildMoveReply(Cn115TitleReplyShape110 shape, ushort op, Cn115TitleMoveRequest110 request, Cn115TitleMoveOutcome110 outcome)
    {
        if (shape == Cn115TitleReplyShape110.Live110)
        {
            int slot = op == OutOfBookOp ? outcome.DestinationSlot : request.Slot;
            return BuildLive110Reply(request.Space, slot, request.Category, request.Index);
        }
        if (op == IntoBookOp)
        {
            int displaySlot = outcome.DisplaySlot >= 0 ? outcome.DisplaySlot : 0;
            return BuildPlacementReply(displaySlot, request.Category, request.Index);
        }
        if (shape == Cn115TitleReplyShape110.Record)
        {
            byte[] record = new byte[24];
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(0, 2), op);
            record[16] = (byte)outcome.SourceSpace;
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(18, 2), (ushort)outcome.SourceSlot);
            record[20] = (byte)outcome.DestinationSpace;
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(22, 2), (ushort)outcome.DestinationSlot);
            return record;
        }
        byte[] echo = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(echo.AsSpan(0, 4), outcome.SourceSpace);
        BinaryPrimitives.WriteInt32LittleEndian(echo.AsSpan(4, 4), outcome.SourceSlot);
        BinaryPrimitives.WriteInt32LittleEndian(echo.AsSpan(8, 4), outcome.DestinationSpace);
        BinaryPrimitives.WriteInt32LittleEndian(echo.AsSpan(12, 4), outcome.DestinationSlot);
        return echo;
    }

    public static byte[] BuildBatchSync(int category, IReadOnlyList<(int Index, uint Item)> entries, int bank = 0)
    {
        var states = new Cn115CanonicalTitleState110[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            var (index, itemId) = entries[i];
            states[i] = new Cn115CanonicalTitleState110(Cn115TitleWire110Store.BookSlot(category, index), itemId, Array.Empty<byte>());
        }
        return BuildBatchSync(category, states, bank);
    }

    public static byte[] BuildBatchSync(int category, IReadOnlyList<Cn115CanonicalTitleState110> entries, int bank = 0)
    {
        // Live 1.1.0 N344: 11B header + 35B/entry, aligned to 8B. Each entry mirrors character_item.state[2..35] with byte[22]=0x04.
        int unpadded = 11 + entries.Count * BatchEntryStride;
        int aligned = (unpadded + 7) & ~7;
        byte[] body = new byte[aligned];
        body[0] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1, 2), bank != 0 ? (ushort)1 : (ushort)0);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(3, 4), category);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(7, 4), entries.Count);
        int cursor = 11;
        foreach (Cn115CanonicalTitleState110 entry in entries)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(cursor, 2), (ushort)entry.Index);
            if (entry.State.Length >= BatchEntryStride)
            {
                entry.State.AsSpan(2, BatchEntryStride - 2).CopyTo(body.AsSpan(cursor + 2, BatchEntryStride - 2));
            }
            else if (entry.State.Length > 2)
            {
                entry.State.AsSpan(2, entry.State.Length - 2).CopyTo(body.AsSpan(cursor + 2, entry.State.Length - 2));
            }
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(cursor + 2, 4), entry.ItemId);
            body[cursor + 22] = BatchEntryStateFlag;
            cursor += BatchEntryStride;
        }
        return body;
    }

    public static byte[] BuildAnimationReply(uint itemId)
    {
        byte[] body = new byte[8];
        body[0] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1, 4), itemId);
        return body;
    }

    public static byte[] BuildEntrySync(int category, int index, uint itemId, int mode = 0)
    {
        byte[] body = new byte[18];
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0, 4), mode);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4, 4), category);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8, 4), index);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(12, 4), unchecked((int)itemId));
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(16, 2), 0);
        return body;
    }

    public static async Task SendAsync(
        GameConnectionState connection,
        byte category,
        ushort opcode,
        byte[] body,
        string label,
        IProtocolLog log,
        CancellationToken ct)
    {
        byte[]? keys = connection.Cn115KeyMaterial;
        if (keys == null || keys.Length != 334)
        {
            return;
        }
        byte[] frame = GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(keys, opcode, body, encrypt: true));
        using CancellationTokenSource sendCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        sendCts.CancelAfter(TimeSpan.FromSeconds(2));
        await connection.Sink.SendAsync(frame, $"CN115 {label} op={opcode}", sendCts.Token).ConfigureAwait(false);
        log.Write(ProtocolLogLevel.Info, label, $"cat={category} op={opcode} bytes={body.Length}", connection.ConnectionId);
    }

    public static async Task RefreshCategoryAsync(
        GameConnectionState connection,
        Cn115TitleWire110Store store,
        long characterId,
        int category,
        IProtocolLog log,
        CancellationToken ct)
    {
        if (category is < 0 or > MaxCategory || characterId <= 0 || connection.Cn115KeyMaterial is not { Length: 334 })
        {
            return;
        }
        Cn115CanonicalTitleState110[] entries = store.CanonicalBookStates(characterId)
            .Where(e => e.Category == category)
            .ToArray();
        await SendAsync(connection, SyncCategory, BatchSyncOp, BuildBatchSync(category, entries, bank: 0), "TITLE-SYNC-BATCH", log, ct).ConfigureAwait(false);
    }

    public static async Task TrySyncLoginAsync(
        GameConnectionState connection,
        Cn115TitleWire110Store store,
        long characterId,
        IProtocolLog log,
        CancellationToken ct)
    {
        if (characterId <= 0 || connection.Session.State != SessionState.CharacterSelected || connection.Cn115KeyMaterial is not { Length: 334 })
        {
            return;
        }
        LoginSyncMarker marker = LoginSyncState.GetOrCreateValue(connection);
        lock (marker)
        {
            if (marker.CharacterId == characterId && marker.Synced)
            {
                return;
            }
            marker.CharacterId = characterId;
            marker.Synced = true;
        }

        List<Cn115CanonicalTitleState110> all = store.CanonicalBookStates(characterId);
        // Live 1.1.0 sends N344 for all 5 categories 0..4 on login (even empty categories), with zero N346.
        for (int category = 0; category <= MaxCategory; category++)
        {
            Cn115CanonicalTitleState110[] entries = all.Where(e => e.Category == category).ToArray();
            await SendAsync(connection, SyncCategory, BatchSyncOp, BuildBatchSync(category, entries, bank: 0), "TITLE-LOGIN-BATCH", log, ct).ConfigureAwait(false);
        }
    }
}

public sealed class Cn115TitleWire110Handler : IGameMessageHandler
{
    private readonly Cn115TitleWire110Store store;

    private readonly ICharacterStore characters;

    private readonly IProtocolLog log;

    private readonly Func<PvfTitleCollectionCatalog?>? collectionFactory;

    private readonly bool allowEquipSource;

    private readonly Cn115TitleReplyShape110 replyShape;

    private readonly Func<long, uint>? getAnimation;

    public byte Category => Cn115TitleBookWire.CategoryWire;

    public ushort OpCode { get; }

    public Cn115TitleWire110Handler(
        Cn115TitleWire110Store store,
        ICharacterStore characters,
        IProtocolLog log,
        ushort opcode,
        Func<PvfTitleCollectionCatalog?>? collectionFactory = null,
        bool allowEquipSource = false,
        Cn115TitleReplyShape110 replyShape = Cn115TitleReplyShape110.Live110,
        Func<long, uint>? getAnimation = null)
    {
        if (opcode is not (Cn115TitleBookWire.IntoBookOp or Cn115TitleBookWire.OutOfBookOp))
        {
            throw new ArgumentOutOfRangeException(nameof(opcode), "Only opcodes 404 (into-book) and 405 (out-of-book) are supported.");
        }
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.characters = characters ?? throw new ArgumentNullException(nameof(characters));
        this.log = log ?? throw new ArgumentNullException(nameof(log));
        this.collectionFactory = collectionFactory;
        this.allowEquipSource = allowEquipSource;
        this.replyShape = replyShape;
        this.getAnimation = getAnimation;
        OpCode = opcode;
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long accountId
            || connection.Session.SelectedCharacterId is not long characterId)
        {
            return;
        }
        if (characters.Find(accountId, characterId) == null)
        {
            return;
        }
        byte[] body;
        try
        {
            body = Cn115TitleBookWire.OpenBody(connection, OpCode, frame.Span);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
        {
            log.Write(ProtocolLogLevel.Warn, "TITLE-110", $"op={OpCode} body decrypt failed: {ex.Message}", connection.ConnectionId);
            return;
        }
        if (body.Length < Cn115TitleBookWire.MinimumBodyBytes)
        {
            log.Write(ProtocolLogLevel.Warn, "TITLE-110", $"op={OpCode} body={body.Length}B < {Cn115TitleBookWire.MinimumBodyBytes}B", connection.ConnectionId);
            return;
        }

        Cn115TitleMoveRequest110 request = Cn115TitleBookWire.ParseMoveRequest(body, OpCode);
        string? validationError = Cn115TitleBookWire.ValidateMoveRequest(request);
        if (validationError != null)
        {
            log.Write(ProtocolLogLevel.Warn, "TITLE-110", $"op={OpCode} rejected: {validationError}", connection.ConnectionId);
            return;
        }

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int sourceItemId = OpCode == Cn115TitleBookWire.IntoBookOp
            ? store.PeekSourceItem(accountId, characterId, request.Space, request.Slot)
            : 0;
        if (OpCode == Cn115TitleBookWire.IntoBookOp)
        {
            string? ownerError = Cn115TitleBookWire.ValidateOwner(request.Owner, characterId, sourceItemId);
            if (ownerError != null)
            {
                log.Write(ProtocolLogLevel.Warn, "TITLE-110", $"op={OpCode} rejected: {ownerError}", connection.ConnectionId);
                return;
            }
        }

        Cn115TitleMoveOutcome110 outcome;
        int effectiveCategory = request.Category;
        int effectiveIndex = request.Index;

        if (OpCode == Cn115TitleBookWire.IntoBookOp)
        {
            outcome = store.IntoBook(accountId, characterId, request.Space, request.Slot, request.Category, request.Index, now, allowEquipSource);
            if (!outcome.Applied && outcome.SlotOccupied && sourceItemId > 0 && collectionFactory?.Invoke() is { } catalog)
            {
                if (catalog.TryGet((uint)sourceItemId, out int cat, out int idx) && (cat != request.Category || idx != request.Index))
                {
                    outcome = store.IntoBook(accountId, characterId, request.Space, request.Slot, cat, idx, now, allowEquipSource);
                    if (outcome.Applied)
                    {
                        effectiveCategory = cat;
                        effectiveIndex = idx;
                    }
                }
                else
                {
                    using ITitleCollectionSlotReservation? reservation = catalog.TryReserve((uint)sourceItemId);
                    if (reservation != null && (reservation.Category != request.Category || reservation.Index != request.Index))
                    {
                        outcome = store.IntoBook(accountId, characterId, request.Space, request.Slot, reservation.Category, reservation.Index, now, allowEquipSource);
                        if (outcome.Applied)
                        {
                            reservation.Commit();
                            effectiveCategory = reservation.Category;
                            effectiveIndex = reservation.Index;
                        }
                    }
                }
            }
        }
        else
        {
            outcome = store.OutOfBook(accountId, characterId, request.Space, request.Slot, request.Category, request.Index, now);
        }

        if (!outcome.Applied)
        {
            log.Write(ProtocolLogLevel.Warn, "TITLE-110", $"op={OpCode} not applied: {outcome.Reason}", connection.ConnectionId);
            return;
        }

        var effectiveRequest = request with { Category = effectiveCategory, Index = effectiveIndex };
        byte[] replyBody = Cn115TitleBookWire.BuildMoveReply(replyShape, OpCode, effectiveRequest, outcome);
        await Cn115TitleBookWire.SendAsync(connection, Cn115TitleBookWire.CategoryWire, OpCode, replyBody, "TITLE-110-REPLY", log, ct).ConfigureAwait(false);

        if (OpCode == Cn115TitleBookWire.IntoBookOp && outcome.ItemId > 0)
        {
            if (request.Space is 0 or 3)
            {
                byte[] slotBody = Cn110EquipmentEditWire.Slot(new ItemAddress((byte)request.Space, (short)request.Slot), null);
                await Cn115TitleBookWire.SendAsync(connection, Cn115TitleBookWire.SyncCategory, 14, slotBody, "TITLE-110-SLOT", log, ct).ConfigureAwait(false);
            }
            await Cn115TitleBookWire.RefreshCategoryAsync(connection, store, characterId, effectiveCategory, log, ct).ConfigureAwait(false);
            if (getAnimation != null)
            {
                uint animItem = getAnimation(characterId);
                await Cn115TitleBookWire.SendAsync(connection, Cn115TitleBookWire.CategoryWire, Cn115TitleBookWire.AnimationOp, Cn115TitleBookWire.BuildAnimationReply(animItem), "TITLE-110-ANIM", log, ct).ConfigureAwait(false);
            }
        }
        else if (OpCode == Cn115TitleBookWire.OutOfBookOp)
        {
            if (outcome.DestinationSpace is 0 or 3 && outcome.ItemState is { Length: 212 })
            {
                byte[] slotBody = Cn110EquipmentEditWire.Slot(new ItemAddress((byte)outcome.DestinationSpace, (short)outcome.DestinationSlot), outcome.ItemState);
                await Cn115TitleBookWire.SendAsync(connection, Cn115TitleBookWire.SyncCategory, 14, slotBody, "TITLE-110-SLOT", log, ct).ConfigureAwait(false);
            }
            await Cn115TitleBookWire.RefreshCategoryAsync(connection, store, characterId, effectiveCategory, log, ct).ConfigureAwait(false);
            if (getAnimation != null)
            {
                uint animItem = getAnimation(characterId);
                await Cn115TitleBookWire.SendAsync(connection, Cn115TitleBookWire.CategoryWire, Cn115TitleBookWire.AnimationOp, Cn115TitleBookWire.BuildAnimationReply(animItem), "TITLE-110-ANIM", log, ct).ConfigureAwait(false);
            }
        }
    }
}
