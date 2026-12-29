#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record WeddingGift1028Request(uint Dword0, uint Dword4, int TextByteLength, byte[] EncodedText, byte[] RawLogicalBody);
/// <summary>Current-baseline C1028 two raw dwords followed by a byte string.</summary>
public static class WeddingGift1028Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length >= 29 && ((frame.Length - 13) & 7) == 0)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 1028
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int CipherBlockSize = 8;
    public static bool TryRead(ReadOnlySpan<byte> body, out WeddingGift1028Request? request)
    {
        request = null;
        if (body.Length < 12) return false;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(8, 4));
        if (count > (uint)(body.Length - 12)) return false;
        int length = (int)count;
        int logical = 12 + length;
        long padded = ((long)logical + CipherBlockSize - 1) / CipherBlockSize * CipherBlockSize;
        if (body.Length != logical && body.Length != padded) return false;
        if (body.Slice(12, length).IndexOf((byte)0) >= 0) return false;
        for (int i = logical; i < body.Length; i++) if (body[i] != 0) return false;
        request = new WeddingGift1028Request(BinaryPrimitives.ReadUInt32LittleEndian(body),
            BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4, 4)), length,
            body.Slice(12, length).ToArray(), body.Slice(0, logical).ToArray());
        return true;
    }
}
