#nullable enable
using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public sealed record DevelopersNote785Request(int ByteLength, byte[] EncodedText, byte[] RawLogicalBody);

/// <summary>Current-baseline C785 length-prefixed byte string from140CD3F50/14208D180.</summary>
public static class DevelopersNote785Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length >= 21 && ((frame.Length - 13) & 7) == 0)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 785
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int CipherBlockSize = 8;

    // The native writer takes strlen after conversion, writes u32 length and bytes.
    // Encoding and business meaning remain unproven. Preserve the original bytes.
    public static bool TryRead(ReadOnlySpan<byte> body, out DevelopersNote785Request? request)
    {
        request = null;
        if (body.Length < 4) return false;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(body);
        if (count > (uint)(body.Length - 4)) return false;
        int length = (int)count;
        int logical = 4 + length;
        long padded = ((long)logical + CipherBlockSize - 1) / CipherBlockSize * CipherBlockSize;
        if (body.Length != logical && body.Length != padded) return false;
        if (body.Slice(4, length).IndexOf((byte)0) >= 0) return false;
        for (int i = logical; i < body.Length; i++)
            if (body[i] != 0) return false;
        request = new DevelopersNote785Request(length, body.Slice(4, length).ToArray(), body.Slice(0, logical).ToArray());
        return true;
    }
}
