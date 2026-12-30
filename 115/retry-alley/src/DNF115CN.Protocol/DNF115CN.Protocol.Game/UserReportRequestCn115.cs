#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
/// <summary>Current-baseline sub_1470ECE00 copies exactly 1200 bytes.</summary>
public sealed record UserReportRequest(uint RawKind, int Reason0, int Reason1, int Reason2, byte[] Payload);
public static class UserReportRequestCn115
{
    public const int LogicalLength = 1200;
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => frame.Length == 1213
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 2157
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public static bool TryRead(ReadOnlySpan<byte> body, out UserReportRequest? report)
    {
        report = null;
        if (body.Length != LogicalLength) return false;
        // Byte zero is preserved. The native local does not prove its initialization.
        report = new UserReportRequest(BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(body.Slice(5, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(body.Slice(9, 4)),
            BinaryPrimitives.ReadInt32LittleEndian(body.Slice(13, 4)), body.ToArray());
        return true;
    }
}
