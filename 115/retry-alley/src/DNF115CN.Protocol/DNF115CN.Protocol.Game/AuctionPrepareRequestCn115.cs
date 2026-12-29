using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

/// <summary>Exact C182 emission at 142e42ed4..142e431b7. Opaque hints never authorize assets.</summary>
public sealed record AuctionPrepareRequestCn115(byte ViewKind, uint ItemId,
    byte Property34, byte Property44, byte Property80, uint ConditionalValue,
    byte SubtypeScalar, byte Reserved, byte InventorySpace, ushort InventorySlot)
{
    public const ushort OpCode = 182;
    public const int BodyLength = 17;

    public bool SupportsOrdinaryPreview(out string reason)
    {
        reason = "unsupported C182 view or inventory address";
        if (ViewKind != 0 || Reserved != 0 || InventorySpace != 0
            || InventorySlot > short.MaxValue || ItemId is 0 or uint.MaxValue) return false;
        reason = string.Empty;
        return true;
    }

    public static bool TryParse(ReadOnlySpan<byte> body, out AuctionPrepareRequestCn115? request, out string error)
    {
        request = null;
        error = "invalid C182 extent or padding";
        // Slot0 is XTEA-BE/block8: the server's minimum extent is24. The actual
        // client run emitted a32-byte ciphertext extent. Its outer alignment
        // remains unproved; accept only these fixed extents with a zero tail.
        if (body.Length is not (BodyLength or 24 or 32)
            || body[BodyLength..].IndexOfAnyExcept((byte)0) >= 0) return false;
        request = new(body[0], BinaryPrimitives.ReadUInt32LittleEndian(body[1..]),
            body[5], body[6], body[7], BinaryPrimitives.ReadUInt32LittleEndian(body[8..]),
            body[12], body[13], body[14], BinaryPrimitives.ReadUInt16LittleEndian(body[15..]));
        error = string.Empty;
        return true;
    }
}
