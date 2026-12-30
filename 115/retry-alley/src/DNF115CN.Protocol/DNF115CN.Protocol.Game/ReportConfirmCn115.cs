#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace DNF115CN.Protocol.Game;

/// <summary>Current CN115 C137 sender layouts, with unresolved sender variants preserved.</summary>
public static class ReportConfirmCn115
{
    public const int MinimumRequestLength = 11;
    private const ulong TrailingValueTypes = 0xF9FC31EC000UL;

    public sealed record Candidate(bool ExtendedSender, byte[] FirstStringBytes,
        byte[]? SecondStringBytes, ushort RawCode, ulong? RawContext,
        ulong[] RawValues, uint? RawTrailingValue, uint? RawType38Value, int LogicalLength);
    public sealed record Request(uint RawType, byte RawSelector, byte[] RawBody, Candidate[] Candidates);

    public static bool HasSecondString(uint type) => type is 0 or 1 or 2 or 5 or 7 or 8 or 10 or 11 or 12 or 13;
    public static bool HasTrailingValue(uint type) => type == 44 || (type <= 43 && (TrailingValueTypes & (1UL << (int)type)) != 0);

    /// <summary>Validate the native encrypted C1/137 envelope before opening its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => frame.Length >= 29
        && (frame.Length - 13) % 8 == 0 && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 137
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public static bool TryRead(ReadOnlySpan<byte> body, out Request? request)
    {
        request = null;
        if (body.Length < MinimumRequestLength) return false;
        uint type = BinaryPrimitives.ReadUInt32LittleEndian(body);
        var candidates = new List<Candidate>(2);
        // 146AE7B40 emits a basic layout with a dynamically supplied type.
        // 146BB4470 emits the same basic layout for type 4.
        if (TryVariant(body, type, false, out var basic)) candidates.Add(basic!);
        // 146AF2040 conditionally extends the layout. Zero cipher padding can
        // make both layouts valid, so the caller receives both candidates.
        if ((HasSecondString(type) || HasTrailingValue(type) || type == 38)
            && TryVariant(body, type, true, out var extended)) candidates.Add(extended!);
        if (candidates.Count == 0) return false;
        request = new(type, body[4], body.ToArray(), candidates.ToArray());
        return true;
    }

    private static bool TryVariant(ReadOnlySpan<byte> body, uint type, bool extended, out Candidate? candidate)
    {
        candidate = null;
        var reader = new Reader(body, 5);
        if (!reader.ReadString(out var first)) return false;
        byte[]? second = null;
        if (extended && HasSecondString(type) && !reader.ReadString(out second)) return false;
        if (!reader.ReadU16(out ushort rawCode)) return false;
        ulong? context = null;
        ulong[] values = Array.Empty<ulong>();
        if (extended && type is >= 10 and <= 13)
        {
            if (!reader.ReadU64(out ulong rawContext) || !reader.ReadU32(out uint count)
                || count > (uint)(reader.Remaining / sizeof(ulong))) return false;
            context = rawContext;
            values = new ulong[(int)count];
            for (int i = 0; i < values.Length; i++)
            {
                if (!reader.ReadU64(out values[i])) return false;
            }
        }
        uint? trailing = null, type38 = null;
        if (extended && HasTrailingValue(type))
        {
            if (!reader.ReadU32(out uint value)) return false;
            trailing = value;
        }
        if (extended && type == 38)
        {
            if (!reader.ReadU32(out uint value)) return false;
            type38 = value;
        }
        int logical = reader.Offset;
        int padding = (8 - (logical & 7)) & 7;
        if (body.Length != logical && body.Length - logical != padding) return false;
        if (body[logical..].IndexOfAnyExcept((byte)0) >= 0) return false;
        candidate = new(extended, first!, second, rawCode, context, values, trailing, type38, logical);
        return true;
    }

    private ref struct Reader
    {
        private readonly ReadOnlySpan<byte> body;
        public Reader(ReadOnlySpan<byte> body, int offset)
        {
            this.body = body;
            Offset = offset;
        }
        public int Offset { get; private set; }
        public int Remaining => body.Length - Offset;
        public bool ReadU16(out ushort value)
        {
            value = 0;
            if (Remaining < sizeof(ushort)) return false;
            value = BinaryPrimitives.ReadUInt16LittleEndian(body[Offset..]);
            Offset += sizeof(ushort);
            return true;
        }
        public bool ReadU32(out uint value)
        {
            value = 0;
            if (Remaining < sizeof(uint)) return false;
            value = BinaryPrimitives.ReadUInt32LittleEndian(body[Offset..]);
            Offset += sizeof(uint);
            return true;
        }
        public bool ReadU64(out ulong value)
        {
            value = 0;
            if (Remaining < sizeof(ulong)) return false;
            value = BinaryPrimitives.ReadUInt64LittleEndian(body[Offset..]);
            Offset += sizeof(ulong);
            return true;
        }
        public bool ReadString(out byte[]? value)
        {
            value = null;
            if (!ReadU32(out uint length) || length > (uint)Remaining) return false;
            value = body.Slice(Offset, (int)length).ToArray();
            Offset += (int)length;
            return true;
        }
    }
}
