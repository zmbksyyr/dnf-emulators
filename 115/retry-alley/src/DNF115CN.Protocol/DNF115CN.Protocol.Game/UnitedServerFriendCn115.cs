using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

/// <summary>CN115 56.2.17.0 C118/C119 shared request serialization. Business meaning remains unassigned.</summary>
public static class UnitedServerFriendCn115
{
    // Native senders 0x147384240, 0x1473845A0 and 0x147384620 use
    // 0x14208D180 (u32 byte count followed by bytes), u8, then another counted string.
    public const int MinimumRequestLength = 9;

    public sealed record Request(byte[] FirstStringBytes, byte Selector, byte[] SecondStringBytes, int LogicalLength);

    /// <summary>Validate the encrypted variable-length C1/118 or C1/119 request envelope.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame, ushort opcode)
    {
        return (opcode == 118 || opcode == 119) && frame.Length >= 29
            && (frame.Length - 13) % 8 == 0 && frame[0] == 1
            && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == opcode
            && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;
    }

    public static bool TryRead(ReadOnlySpan<byte> body, out Request? request)
    {
        request = null;
        if (body.Length < MinimumRequestLength)
            return false;
        uint firstLength = BinaryPrimitives.ReadUInt32LittleEndian(body);
        if (firstLength > (uint)(body.Length - MinimumRequestLength))
            return false;
        int selectorOffset = sizeof(uint) + (int)firstLength;
        int secondPrefixOffset = selectorOffset + sizeof(byte);
        int secondDataOffset = secondPrefixOffset + sizeof(uint);
        uint secondLength = BinaryPrimitives.ReadUInt32LittleEndian(body[secondPrefixOffset..]);
        if (secondLength > (uint)(body.Length - secondDataOffset))
            return false;
        int logicalLength = secondDataOffset + (int)secondLength;
        int paddingLength = (8 - (logicalLength & 7)) & 7;
        if (body.Length != logicalLength && body.Length - logicalLength != paddingLength)
            return false;
        if (body[logicalLength..].IndexOfAnyExcept((byte)0) >= 0)
            return false;
        request = new Request(body.Slice(sizeof(uint), (int)firstLength).ToArray(), body[selectorOffset],
            body.Slice(secondDataOffset, (int)secondLength).ToArray(), logicalLength);
        return true;
    }
}
