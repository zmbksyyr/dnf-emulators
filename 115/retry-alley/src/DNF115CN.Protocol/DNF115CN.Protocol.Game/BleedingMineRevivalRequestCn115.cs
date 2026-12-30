using System;
using System.Buffers.Binary;
using DNF115CN.Protocol.Framing;
namespace DNF115CN.Protocol.Game;
/// <summary>Current CN115 56.2.17.0 C2328 senders flush an empty request.</summary>
public static class BleedingMineRevivalRequestCn115
{
    public const ushort OpCode = 2328;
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
