#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record DailyAttendance1288Request(byte Byte0, uint Dword1, uint Dword5, byte Byte9, byte[] RawLogicalBody);
/// <summary>Current-baseline C1288 packed 10-byte request with raw fields.</summary>
public static class DailyAttendance1288Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 29)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 1288
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 10;
    public const int CipherBlockSize = 8;
    public static bool TryRead(ReadOnlySpan<byte> body, out DailyAttendance1288Request? request)
    {
        request = null;
        if (body.Length != LogicalLength && body.Length != 16) return false;
        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;
        request = new DailyAttendance1288Request(body[0], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5, 4)), body[9], body.Slice(0, LogicalLength).ToArray());
        return true;
    }
}
