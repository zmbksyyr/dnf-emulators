#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record ResponsePeer815Request(byte Byte0, ushort Word1, byte Byte3, int TextByteLength,
    byte[] EncodedText, byte[] RawLogicalBody);
/// <summary>Current-baseline C815 native u8/u16/u8/byte-string request.</summary>
public static class ResponsePeer815Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length >= 29 && ((frame.Length - 13) & 15) == 0)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 815
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int CipherBlockSize = 16;
    public static bool TryRead(ReadOnlySpan<byte> body, out ResponsePeer815Request? request)
    {
        request = null;
        if (body.Length < 8) return false;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4, 4));
        if (count > (uint)(body.Length - 8)) return false;
        int length = (int)count;
        int logical = 8 + length;
        long padded = ((long)logical + CipherBlockSize - 1) / CipherBlockSize * CipherBlockSize;
        if (body.Length != logical && body.Length != padded) return false;
        if (body.Slice(8, length).IndexOf((byte)0) >= 0) return false;
        for (int i = logical; i < body.Length; i++) if (body[i] != 0) return false;
        request = new ResponsePeer815Request(body[0], BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(1, 2)),
            body[3], length, body.Slice(8, length).ToArray(), body.Slice(0, logical).ToArray());
        return true;
    }
}
