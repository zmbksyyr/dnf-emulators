using System;
using System.Buffers.Binary;
using System.IO;
using DNF115CN.Protocol.Framing;

namespace DNF115CN.Protocol.Game;

/// <summary>Pinned C840 senders 146AEA4B0 and 146AED9A0 use two bytes and two u32-length byte strings.</summary>
public static class ReplayFavoriteCn115
{
    // Preserve the text bytes until the encoding and identity fields have been established.
    public sealed record Request(byte Operation, byte Server, byte[] FirstText, byte[] SecondText, int LogicalLength);

    /// <summary>Validate the complete empty C841 or 8-byte-cipher-aligned C840 request frame.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame, ushort opcode)
    {
        if (frame.Length < GameHeaderC2S.Size || frame[0] != 1
            || opcode is not (840 or 841)
            || BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) != opcode
            || BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) != (uint)frame.Length)
            return false;
        int bodyLength = frame.Length - GameHeaderC2S.Size;
        return opcode == 841 ? bodyLength == 0 : bodyLength >= 16 && (bodyLength & 7) == 0;
    }

    public static Request ParseRequest(ReadOnlySpan<byte> body)
    {
        if (body.Length < 10) throw new InvalidDataException("C840 request is truncated");
        int cursor = 2;
        byte[] first = ReadString(body, ref cursor);
        byte[] second = ReadString(body, ref cursor);
        int paddedLength = checked((cursor + 7) & ~7);
        if (body.Length != cursor && body.Length != paddedLength)
            throw new InvalidDataException("C840 invalid transport padding length");
        for (int i = cursor; i < body.Length; i++)
            if (body[i] != 0) throw new InvalidDataException("C840 nonzero transport padding");
        return new Request(body[0], body[1], first, second, cursor);
    }

    public sealed record Entry(byte Server, byte[] Name);

    public static byte[] ChangeSuccess(byte operation)
    {
        if (operation > 1) throw new ArgumentOutOfRangeException(nameof(operation));
        return new byte[] { 1, operation };
    }

    // [SERVER_POLICY] Error zero selects the native generic failure branch.
    public static byte[] Failure() => new byte[] { 0, 0, 0 };

    public static byte[] ListSuccess(System.Collections.Generic.IReadOnlyList<Entry> rows)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte)1);
        writer.Write(checked((uint)rows.Count));
        foreach (var row in rows)
        {
            if (row.Name is null || row.Name.Length is < 1 or > 255 || Array.IndexOf(row.Name, (byte)0) >= 0)
                throw new InvalidDataException("S841 invalid native name length");
            writer.Write(row.Server);
            writer.Write(checked((uint)row.Name.Length));
            writer.Write(row.Name);
            // [SERVER_POLICY] No authoritative cross-server player metadata is
            // available. Preserve the proven three-byte layout with zero values.
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)0);
        }
        return stream.ToArray();
    }
    private static byte[] ReadString(ReadOnlySpan<byte> body, ref int cursor)
    {
        if (body.Length - cursor < 4) throw new InvalidDataException("C840 missing string length");
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(body[cursor..]);
        cursor += 4;
        if (length > (uint)(body.Length - cursor)) throw new InvalidDataException("C840 string exceeds request");
        byte[] result = body.Slice(cursor, checked((int)length)).ToArray();
        cursor += result.Length;
        return result;
    }
}
