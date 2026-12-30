using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

/// <summary>Real C183 142e418f0 emitter:29 bytes, or38 with three u16/u8 helper entries.</summary>
public sealed record AuctionPublishRequestCn115(byte ViewKind, byte InventorySpace, ushort InventorySlot,
    uint ItemId, uint Quantity, int StartBid, int TotalBuyout, int UnitPrice, int DurationHours,
    byte UseAccountVaultGold, byte[] HelperMetadata)
{
    public const ushort OpCode = 183;

    public bool SupportsOrdinaryPublish(out string reason)
    {
        reason = "unsupported C183 fields or amount";
        if (ViewKind != 0 || InventorySpace != 0 || InventorySlot > short.MaxValue
            || ItemId is 0 or uint.MaxValue || Quantity is 0 or > int.MaxValue
            || StartBid != -1 || UnitPrice <= 0 || TotalBuyout <= 0
            || (long)UnitPrice * Quantity != TotalBuyout
            || DurationHours is not (24 or 48) || UseAccountVaultGold != 0
            || HelperMetadata is not { Length: 9 }
            || HelperMetadata.AsSpan().IndexOfAnyExcept((byte)0) >= 0) return false;
        reason = string.Empty;
        return true;
    }

    /// <summary>Canonical semantic body; empty helper records normalize to absent helper.</summary>
    public byte[] CanonicalBody()
    {
        byte[] body = new byte[29];
        body[0] = ViewKind; body[1] = InventorySpace;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), InventorySlot);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), ItemId);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), Quantity);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(12), StartBid);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(16), TotalBuyout);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(20), UnitPrice);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(24), DurationHours);
        body[28] = UseAccountVaultGold;
        return body;
    }

    public static bool TryParse(ReadOnlySpan<byte> body, out AuctionPublishRequestCn115? request, out string error)
    {
        request = null;
        error = "invalid C183 geometry or nonzero cipher padding";
        // C183 slot1 CAST128 block8:29->32 and38->40. Exact bodies are
        // accepted for contract tests. No unknown helper variant is guessed.
        int rawLength = body.Length switch { 29 or 32 => 29, 38 or 40 => 38, _ => 0 };
        if (rawLength == 0 || body[rawLength..].IndexOfAnyExcept((byte)0) >= 0) return false;
        byte[] metadata = rawLength == 38 ? body.Slice(28, 9).ToArray() : new byte[9];
        request = new(body[0], body[1], BinaryPrimitives.ReadUInt16LittleEndian(body[2..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[4..]), BinaryPrimitives.ReadUInt32LittleEndian(body[8..]),
            BinaryPrimitives.ReadInt32LittleEndian(body[12..]), BinaryPrimitives.ReadInt32LittleEndian(body[16..]),
            BinaryPrimitives.ReadInt32LittleEndian(body[20..]), BinaryPrimitives.ReadInt32LittleEndian(body[24..]),
            body[rawLength - 1], metadata);
        error = string.Empty;
        return true;
    }
}
