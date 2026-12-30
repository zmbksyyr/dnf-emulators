using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

/// <summary>Exact-client C186 layout (142e4f080), including both opaque filter blocks.</summary>
public sealed record AuctionSearchRequestCn115(byte ViewKind, uint Offset, byte CategoryFilter,
    byte LevelFilter, ushort SortTag, AuctionSearchRequestCn115.ItemKey[] ItemKeys,
    ushort[] Conditions, byte MinimumGrade, byte MaximumGrade, byte ItemFilter,
    byte[] Conditions168, uint MinimumPrice, uint MaximumPrice, byte[] Conditions48,
    byte Selector18, uint ExtraFilter, byte Selector14, uint[] AdditionalItems, byte[] SearchText)
{
    public const ushort OpCode = 186;
    public const int PageSize = 60;
    public readonly record struct ItemKey(uint ItemId, uint Tag);

    public bool SupportsOrdinarySearch(out string reason)
    {
        reason = "unsupported advanced auction filter";
        if (ViewKind != 0 || Offset > int.MaxValue || CategoryFilter != 0 || LevelFilter != 31
            || SortTag != 0xc79e || MinimumGrade != 0 || MaximumGrade != 8 || ItemFilter != 3
            || Selector18 != 0x12 || Selector14 != 0x0e || ExtraFilter != 0
            || AdditionalItems.Length != 0 || Conditions168.AsSpan().IndexOfAnyExcept((byte)0) >= 0
            || Conditions.Any(value => value != 0 && value != 30000)) return false;
        for (int i = 0; i < Conditions48.Length; i++)
            if (Conditions48[i] != (i < 12 && i % 2 == 0 ? (byte)2 : (byte)0)) return false;
        if (ItemKeys.Any(key => key.ItemId == 0 || key.ItemId == uint.MaxValue || key.Tag != 0)) return false;
        // A byte string has no proven encoding. Nonempty text is usable only when the client
        // already supplied its actual resolved item IDs, never as a guessed server-side name.
        if (SearchText.Length != 0 && ItemKeys.Length == 0) return false;
        if (MinimumPrice > MaximumPrice) { reason = "inverted auction price range"; return false; }
        reason = string.Empty;
        return true;
    }

    public static bool TryParse(ReadOnlySpan<byte> body, out AuctionSearchRequestCn115? request, out string error)
    {
        request = null;
        error = "invalid C186 geometry";
        if (body.Length > 16384) return false;
        try
        {
            Reader r = new(body);
            byte view = r.U8(); uint offset = r.U32(); byte category = r.U8(); byte level = r.U8();
            int count = r.U8(); ushort sort = r.U16();
            if (count > 100) return false; // each exact-client key array is 400 bytes
            ItemKey[] keys = new ItemKey[count];
            for (int i = 0; i < count; i++) keys[i] = new ItemKey(r.U32(), r.U32());
            ushort[] conditions = new ushort[] { r.U16(), r.U16(), r.U16() };
            byte minGrade = r.U8(), maxGrade = r.U8(), itemFilter = r.U8();
            byte[] filters168 = r.Raw(168);
            uint minPrice = r.U32(), maxPrice = r.U32();
            byte[] filters48 = r.Raw(48);
            byte selector18 = r.U8(); uint extra = r.U32(); byte selector14 = r.U8();
            int vectorCount = r.U8(); uint[] vector = new uint[vectorCount];
            for (int i = 0; i < vectorCount; i++) vector[i] = r.U32();
            uint stringLength = r.U32();
            if (stringLength > 4096) return false;
            byte[] text = r.Raw((int)stringLength);
            // C186 selects cipher slot 4 (AES, block16), which zero-pads but never adds
            // an extra aligned block. Also accept an exact unpadded body for contract tests.
            if (!r.EndOrZeroBlockPadding(16)) { error = "invalid C186 cipher padding"; return false; }
            request = new(view, offset, category, level, sort, keys, conditions, minGrade, maxGrade,
                itemFilter, filters168, minPrice, maxPrice, filters48, selector18, extra, selector14, vector, text);
            error = string.Empty;
            return true;
        }
        catch (InvalidDataException) { return false; }
    }

    private ref struct Reader(ReadOnlySpan<byte> source)
    {
        private ReadOnlySpan<byte> bytes = source;
        private int position;
        private ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || count > bytes.Length - position) throw new InvalidDataException("Truncated auction request");
            ReadOnlySpan<byte> part = bytes.Slice(position, count); position += count; return part;
        }
        public byte U8() => Take(1)[0];
        public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        public byte[] Raw(int count) => Take(count).ToArray();
        public bool EndOrZeroBlockPadding(int block) => position == bytes.Length
            || (bytes.Length % block == 0 && bytes.Length - position < block
                && bytes[position..].IndexOfAnyExcept((byte)0) < 0);
    }
}
