using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

/// <summary>CN115 56.2.17.0 C2484 fixed-buffer request. Field business meanings remain unproven.</summary>
public static class RaidPartyInfoCn115
{
    public const int LogicalRequestLength = 51;
    public const int Block17Offset = 4;
    public const int Block30Offset = 21;

    public sealed class Request
    {
        private readonly byte[] bytes;
        internal Request(ReadOnlySpan<byte> body) => bytes = body.ToArray();
        public uint RawPrefix => BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        public ReadOnlySpan<byte> Block17 => bytes.AsSpan(Block17Offset, 17);
        public ReadOnlySpan<byte> Block30 => bytes.AsSpan(Block30Offset, 30);
        public ReadOnlySpan<byte> RawBody => bytes;
    }

    /// <summary>Validate the full C1/2484 frame carrying the encrypted 56-byte request.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame)
    {
        return frame.Length == 69 && frame[0] == 1
            && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 2484
            && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;
    }

    public static bool TryRead(ReadOnlySpan<byte> body, out Request? request)
    {
        request = null;
        if (body.Length != LogicalRequestLength && body.Length != 56)
            return false;
        if (body[LogicalRequestLength..].IndexOfAnyExcept((byte)0) >= 0)
            return false;
        request = new Request(body[..LogicalRequestLength]);
        return true;
    }
}
