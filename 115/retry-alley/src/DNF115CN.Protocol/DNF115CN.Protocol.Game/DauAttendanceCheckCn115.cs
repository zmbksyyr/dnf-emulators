using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

/// <summary>
/// Current CN115 DauAttendanceCheck notification logical payload.
/// Evidence: full current-image S2C(0,2713) callback 0x1444FFFC0 reads 12 bytes;
/// its trace format labels the fields chance, attChkSlot, attChkBitset and attChkCount.
/// This codec does not derive server state, schedule a send, or prove client acceptance.
/// Callers must pass exactly the logical bytes, without transport/cipher padding.
/// </summary>
public static class DauAttendanceCheckCn115
{
    public const byte Category = 0;
    public const ushort Notification = 2713;
    public const int LogicalLength = 12;

    public readonly record struct NotificationData(ushort Chance, uint AttChkSlot, uint AttChkBitset, ushort AttChkCount);

    public static NotificationData Parse(byte category, ushort opcode, ReadOnlySpan<byte> logicalBody)
    {
        if (category != Category || opcode != Notification)
            throw new InvalidDataException("Not a DauAttendanceCheck notification");
        if (logicalBody.Length != LogicalLength)
            throw new InvalidDataException($"Expected {LogicalLength} logical bytes, got {logicalBody.Length}");
        return new NotificationData(
            BinaryPrimitives.ReadUInt16LittleEndian(logicalBody),
            BinaryPrimitives.ReadUInt32LittleEndian(logicalBody.Slice(2)),
            BinaryPrimitives.ReadUInt32LittleEndian(logicalBody.Slice(6)),
            BinaryPrimitives.ReadUInt16LittleEndian(logicalBody.Slice(10)));
    }

    public static byte[] Build(NotificationData value)
    {
        byte[] body = new byte[LogicalLength];
        BinaryPrimitives.WriteUInt16LittleEndian(body, value.Chance);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2), value.AttChkSlot);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(6), value.AttChkBitset);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(10), value.AttChkCount);
        return body;
    }
}