#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record RawTransfer1488Request(byte PrefixRawU8, uint Slot0RawU32At0, uint Slot0RawU32At4, byte Slot0RawU8At8, uint Slot0RawTail9, uint Slot1RawU32At0, uint Slot1RawU32At4, byte Slot1RawU8At8, uint Slot1RawTail9, uint Slot2RawU32At0, uint Slot2RawU32At4, byte Slot2RawU8At8, uint Slot2RawTail9, uint Slot3RawU32At0, uint Slot3RawU32At4, byte Slot3RawU8At8, uint Slot3RawTail9, uint Slot4RawU32At0, uint Slot4RawU32At4, byte Slot4RawU8At8, uint Slot4RawTail9, uint Slot5RawU32At0, uint Slot5RawU32At4, byte Slot5RawU8At8, uint Slot5RawTail9, uint Slot6RawU32At0, uint Slot6RawU32At4, byte Slot6RawU8At8, uint Slot6RawTail9, uint Slot7RawU32At0, uint Slot7RawU32At4, byte Slot7RawU8At8, uint Slot7RawTail9, byte[] RawLogicalBody);
/// <summary>Current-baseline C1488 packed 105-byte request with raw fields.</summary>
public static class RawTransfer1488Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 125)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 1488
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 105;
    public const int CipherBlockSize = 16;
    public static bool TryRead(ReadOnlySpan<byte> body, out RawTransfer1488Request? request)
    {
        request = null;
        if (body.Length != LogicalLength && body.Length != 112) return false;
        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;
        request = new RawTransfer1488Request(body[0], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5, 4)), body[9], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(10, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(14, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(18, 4)), body[22], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(23, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(27, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(31, 4)), body[35], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(36, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(40, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(44, 4)), body[48], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(49, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(53, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(57, 4)), body[61], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(62, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(66, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(70, 4)), body[74], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(75, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(79, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(83, 4)), body[87], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(88, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(92, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(96, 4)), body[100], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(101, 4)), body.Slice(0, LogicalLength).ToArray());
        return true;
    }
}
