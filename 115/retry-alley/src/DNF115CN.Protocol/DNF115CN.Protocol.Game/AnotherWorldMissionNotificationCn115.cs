using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

/// <summary>
/// Current-baseline AnotherWorldMission S2C(0,2592) client-consumed logical layout.
/// Current image callback 0x1404A9190 reads a signed count, max(count,0) 12-byte
/// records, and one raw byte. Record +0 is a signed lookup key; +4 is read as
/// ushort in a bounded branch; +8 is used as a bitset. Bytes +6..+7 are opaque.
/// This codec does not infer field names, state, eligibility, padding, timing,
/// or register/send a packet. Parsing reports the consumed length separately,
/// because any subsequent transport padding or payload is not classified.
/// </summary>
public static class AnotherWorldMissionNotificationCn115
{
    public const byte Category = 0;
    public const ushort Notification = 2592;
    public const int RecordLength = 12;
    public const int MinimumLogicalLength = 5;

    public readonly record struct Record(int Key, ushort Field4, ushort Opaque6, uint Field8);

    public sealed record Parsed(int DeclaredCount, IReadOnlyList<Record> Records, byte RawFlag, int ConsumedBytes);

    public static Parsed Parse(byte category, ushort opcode, ReadOnlySpan<byte> body)
    {
        if (category != Category || opcode != Notification)
            throw new InvalidDataException("Not an AnotherWorldMission notification");
        if (body.Length < MinimumLogicalLength)
            throw new InvalidDataException("Missing count or trailing byte");
        int declaredCount = BinaryPrimitives.ReadInt32LittleEndian(body);
        int recordCount = Math.Max(declaredCount, 0);
        if (recordCount > (body.Length - MinimumLogicalLength) / RecordLength)
            throw new InvalidDataException("Truncated notification records or trailing byte");
        var records = new Record[recordCount];
        int offset = sizeof(int);
        for (int i = 0; i < records.Length; i++, offset += RecordLength)
        {
            ReadOnlySpan<byte> row = body.Slice(offset, RecordLength);
            records[i] = new Record(
                BinaryPrimitives.ReadInt32LittleEndian(row),
                BinaryPrimitives.ReadUInt16LittleEndian(row.Slice(4)),
                BinaryPrimitives.ReadUInt16LittleEndian(row.Slice(6)),
                BinaryPrimitives.ReadUInt32LittleEndian(row.Slice(8)));
        }
        return new Parsed(declaredCount, records, body[offset], offset + 1);
    }

    /// <summary>Build only the consumed logical bytes from caller-supplied fields.</summary>
    public static byte[] Build(int declaredCount, IReadOnlyList<Record> records, byte rawFlag)
    {
        ArgumentNullException.ThrowIfNull(records);
        int expected = Math.Max(declaredCount, 0);
        if (records.Count != expected)
            throw new ArgumentException("Record count does not match declared count", nameof(records));
        int length = checked(MinimumLogicalLength + expected * RecordLength);
        byte[] body = new byte[length];
        BinaryPrimitives.WriteInt32LittleEndian(body, declaredCount);
        int offset = sizeof(int);
        for (int i = 0; i < expected; i++, offset += RecordLength)
        {
            Record row = records[i];
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset), row.Key);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset + 4), row.Field4);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset + 6), row.Opaque6);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset + 8), row.Field8);
        }
        body[offset] = rawFlag;
        return body;
    }
}