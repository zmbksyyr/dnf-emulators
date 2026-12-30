using System;
using System.IO;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace DNF115CN.Protocol.Game;

/// <summary>
/// The current-baseline client S2C(0,2550) callback consumes 130 bytes into
/// the activity manager. Only this prefix is established; bytes remain opaque.
/// This codec does not infer state, eligibility, suffix/padding or send timing,
/// and does not register a handler or send a packet.
/// </summary>
public static class BuliangrenStateNotificationCn115
{
    public const byte Category = 0;
    public const ushort Notification = 2550;
    public const int ConsumedLength = 130;

    public sealed record Parsed(byte[] ConsumedPrefix, int ConsumedBytes);

    public static Parsed Parse(byte category, ushort opcode, ReadOnlySpan<byte> body)
    {
        if (category != Category || opcode != Notification)
            throw new InvalidDataException("Not a Buliangren state notification");
        if (body.Length < ConsumedLength)
            throw new InvalidDataException("Truncated Buliangren state prefix");
        return new Parsed(body.Slice(0, ConsumedLength).ToArray(), ConsumedLength);
    }

    /// <summary>Build only the client-consumed prefix from caller-supplied bytes.</summary>
    public static byte[] Build(ReadOnlySpan<byte> prefix)
    {
        if (prefix.Length != ConsumedLength)
            throw new ArgumentException("State prefix must contain exactly 130 bytes", nameof(prefix));
        return prefix.ToArray();
    }

    /// <summary>Client-observed six-byte row, with business meanings left unassigned.</summary>
    public readonly record struct MissionRow(int RawValue, byte Raw4, byte Raw5);

    /// <summary>First 46 bytes remain opaque; each group preserves current-client row order.</summary>
    public sealed record Projected(byte[] Opaque46, IReadOnlyList<MissionRow> Daily,
        IReadOnlyList<MissionRow> Weekly, IReadOnlyList<MissionRow> Accum);

    public static Projected Project(byte category, ushort opcode, ReadOnlySpan<byte> body)
    {
        Parsed parsed = Parse(category, opcode, body);
        ReadOnlySpan<byte> prefix = parsed.ConsumedPrefix;
        return new Projected(prefix.Slice(0, 46).ToArray(), ReadRows(prefix, 46, 2),
            ReadRows(prefix, 58, 2), ReadRows(prefix, 70, 10));
    }

    /// <summary>Reconstruct the observed 130-byte prefix from caller-supplied data.</summary>
    public static byte[] BuildProjected(Projected value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Opaque46 is null || value.Opaque46.Length != 46)
            throw new ArgumentException("Opaque prefix must contain 46 bytes", nameof(value));
        if (value.Daily is null || value.Daily.Count != 2 ||
            value.Weekly is null || value.Weekly.Count != 2 ||
            value.Accum is null || value.Accum.Count != 10)
            throw new ArgumentException("Mission row counts must be 2, 2 and 10", nameof(value));
        byte[] result = new byte[ConsumedLength];
        value.Opaque46.CopyTo(result, 0);
        WriteRows(result, 46, value.Daily);
        WriteRows(result, 58, value.Weekly);
        WriteRows(result, 70, value.Accum);
        return result;
    }

    private static IReadOnlyList<MissionRow> ReadRows(ReadOnlySpan<byte> prefix, int start, int count)
    {
        var rows = new MissionRow[count];
        for (int i = 0; i < count; i++)
        {
            int at = start + i * 6;
            rows[i] = new MissionRow(BinaryPrimitives.ReadInt32LittleEndian(prefix.Slice(at, 4)),
                prefix[at + 4], prefix[at + 5]);
        }
        return Array.AsReadOnly(rows);
    }

    private static void WriteRows(Span<byte> result, int start, IReadOnlyList<MissionRow> rows)
    {
        for (int i = 0; i < rows.Count; i++)
        {
            int at = start + i * 6;
            MissionRow row = rows[i];
            BinaryPrimitives.WriteInt32LittleEndian(result.Slice(at, 4), row.RawValue);
            result[at + 4] = row.Raw4;
            result[at + 5] = row.Raw5;
        }
    }
}