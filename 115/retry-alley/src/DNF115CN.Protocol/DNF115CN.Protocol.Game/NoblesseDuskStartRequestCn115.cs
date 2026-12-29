using System;
using System.Buffers.Binary;
using DNF115CN.Protocol.Framing;

namespace DNF115CN.Protocol.Game;

/// <summary>CN115 56.2.17.0 Noblesse Dusk start senders flush an empty request body.</summary>
public static class NoblesseDuskStartRequestCn115
{
    public const ushort OpCode = 2084;
    public const int LogicalLength = 0;

    public static bool TryRead(ReadOnlySpan<byte> body) => body.IsEmpty;

    public static bool TryReadFrame(ReadOnlySpan<byte> frame)
    {
        return frame.Length == GameHeaderC2S.Size
            && frame[0] == 1
            && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == OpCode
            && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == GameHeaderC2S.Size
            && TryRead(frame.Slice(GameHeaderC2S.Size));
    }
}
