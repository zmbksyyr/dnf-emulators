#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record ScenePlayer842Request(int TextByteLength, byte[] EncodedText, byte TrailingValue, byte[] RawLogicalBody);
/// <summary>Current-baseline C842 u32-length byte string followed by a raw byte.</summary>
public static class ScenePlayer842Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length >= 29 && ((frame.Length - 13) & 15) == 0)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 842
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int CipherBlockSize = 16;
    public static bool TryRead(ReadOnlySpan<byte> body, out ScenePlayer842Request? request)
    {
        request = null;
        if (body.Length < 5) return false;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(body);
        if (count > (uint)(body.Length - 5)) return false;
        int length = (int)count;
        int logical = 5 + length;
        long padded = ((long)logical + CipherBlockSize - 1) / CipherBlockSize * CipherBlockSize;
        if (body.Length != logical && body.Length != padded) return false;
        if (body.Slice(4, length).IndexOf((byte)0) >= 0) return false;
        for (int i = logical; i < body.Length; i++) if (body[i] != 0) return false;
        request = new ScenePlayer842Request(length, body.Slice(4, length).ToArray(), body[4 + length], body.Slice(0, logical).ToArray());
        return true;
    }
}
