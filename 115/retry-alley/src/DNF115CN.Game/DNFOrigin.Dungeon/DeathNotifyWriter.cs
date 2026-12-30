using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace DNFOrigin.Dungeon;

/// <summary>
/// Writer for opcode 38 (server to client death / ground-drop notification).
///
/// Two shapes exist and both are accepted by the client:
///   death only : 16 bytes, actor at [0..2), 0xFF marker at [6], 5 byte trailer at [9..14)
///   with rows  : 14 + 224*n bytes, actor at [0..2), row count at [2..4),
///                n rows of 224 bytes, then 0xFF at +2, boss flag at +4,
///                5 byte trailer at +5..+10
///
/// This writer is a clean-room implementation of that layout; it does not call into the
/// game assembly, which keeps the prototype buildable on its own.
/// </summary>
public static class DeathNotifyWriter
{
    public const ushort Opcode = 38;

    public const int RowSize = 224;

    public const int RowBlockOffset = 4;

    public const int TailSize = 10;

    public const int HeaderSize = RowBlockOffset + TailSize;

    public const int DeathOnlySize = 16;

    public const int TrailerSize = 5;

    public const int MaxRowsPerPacket = 255;

    public static byte[] DeathOnly(ushort actor, ReadOnlySpan<byte> trailer)
    {
        RequireTrailer(trailer);
        byte[] body = new byte[DeathOnlySize];
        BinaryPrimitives.WriteUInt16LittleEndian(body, actor);
        body[6] = byte.MaxValue;
        trailer.CopyTo(body.AsSpan(9));
        return body;
    }

    public static byte[] DeathWithDrops(ushort actor, IReadOnlyList<DropRow> rows, bool boss, ReadOnlySpan<byte> trailer)
    {
        ArgumentNullException.ThrowIfNull(rows);
        RequireTrailer(trailer);

        if (rows.Count == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(rows), "Use DeathOnly for a zero-row notification");
        }

        if (rows.Count > MaxRowsPerPacket)
        {
            throw new ArgumentOutOfRangeException(nameof(rows), $"At most {MaxRowsPerPacket} rows fit one body");
        }

        byte[] body = new byte[HeaderSize + (RowSize * rows.Count)];
        BinaryPrimitives.WriteUInt16LittleEndian(body, actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), (ushort)rows.Count);

        int offset = RowBlockOffset;
        foreach (DropRow row in rows)
        {
            if (!row.IsValid)
            {
                throw new ArgumentException($"Invalid ground row key={row.Key}", nameof(rows));
            }

            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset), row.Key);
            row.Core.CopyTo(body.AsSpan(offset + 4));
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset + 216), row.Flags);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset + 220), row.Owner);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset + 222), row.Actor);
            offset += RowSize;
        }

        // Sentinel row: the client stops reading rows when it sees 0xFF two bytes into
        // the next slot, then reads the boss flag and the trailer.
        body[offset + 2] = byte.MaxValue;
        body[offset + 4] = boss ? (byte)1 : (byte)0;
        trailer.CopyTo(body.AsSpan(offset + 5));
        return body;
    }

    public static bool IsDeathOnly(ReadOnlySpan<byte> body) => body.Length == DeathOnlySize;

    public static ushort ReadActor(ReadOnlySpan<byte> body)
    {
        if (body.Length < 4)
        {
            throw new ArgumentException("Body is too short to carry an actor", nameof(body));
        }

        return BinaryPrimitives.ReadUInt16LittleEndian(body);
    }

    public static int ReadRowCount(ReadOnlySpan<byte> body)
    {
        if (body.Length < 4)
        {
            throw new ArgumentException("Body is too short to carry a row count", nameof(body));
        }

        return BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
    }

    public static bool ReadBossFlag(ReadOnlySpan<byte> body)
    {
        int count = ReadRowCount(body);
        int tail = RowBlockOffset + (RowSize * count);
        if (body.Length < tail + TailSize)
        {
            throw new ArgumentException("Body tail is truncated", nameof(body));
        }

        return body[tail + 4] != 0;
    }

    public static DropRow[] ReadRows(ReadOnlySpan<byte> body)
    {
        int count = ReadRowCount(body);
        int required = HeaderSize + (RowSize * count);
        if (count == 0 || body.Length != required)
        {
            throw new ArgumentException($"Unexpected body size {body.Length} for {count} rows", nameof(body));
        }

        DropRow[] rows = new DropRow[count];
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> slot = body.Slice(RowBlockOffset + (RowSize * i), RowSize);
            rows[i] = new DropRow(
                BinaryPrimitives.ReadUInt32LittleEndian(slot),
                slot.Slice(4, DropRow.CoreLength).ToArray(),
                BinaryPrimitives.ReadUInt32LittleEndian(slot[216..]),
                BinaryPrimitives.ReadUInt16LittleEndian(slot[220..]),
                BinaryPrimitives.ReadUInt16LittleEndian(slot[222..]));
        }

        return rows;
    }

    private static void RequireTrailer(ReadOnlySpan<byte> trailer)
    {
        if (trailer.Length != TrailerSize)
        {
            throw new ArgumentException($"Death trailer must be {TrailerSize} bytes, got {trailer.Length}", nameof(trailer));
        }
    }
}
