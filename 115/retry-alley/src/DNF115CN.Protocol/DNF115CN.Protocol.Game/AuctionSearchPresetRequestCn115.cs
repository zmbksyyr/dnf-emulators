using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;

/// <summary>The pinned sender 0x140853EF0 copies category, slot and one 741-byte preset.</summary>
public sealed record AuctionSearchPresetRequestCn115(byte Category, byte Slot, byte[] Payload)
{
    public const ushort OpCode = 2012;
    public const int LogicalLength = 743;
    public const int PayloadLength = 741;
    public const int PaddedLength = 744;
    public const int FrameLength = 13 + PaddedLength;

    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame)
    {
        return frame.Length == FrameLength
            && frame[0] == 1
            && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == OpCode
            && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == FrameLength;
    }


    public static bool TryRead(ReadOnlySpan<byte> body, out AuctionSearchPresetRequestCn115? request)
    {
        request = null;
        if (body.Length != LogicalLength && body.Length != PaddedLength) return false;
        if (body.Length == PaddedLength && body[LogicalLength] != 0) return false;
        request = new(body[0], body[1], body.Slice(2, PayloadLength).ToArray());
        return true;
    }
}
