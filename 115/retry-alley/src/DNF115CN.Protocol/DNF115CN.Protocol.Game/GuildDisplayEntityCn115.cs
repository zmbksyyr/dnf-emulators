using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

/// <summary>Mode0 N2 native display-key/name/flags fields. RawIdentity and the
/// two scalars intentionally have no guessed persistent guild/rank semantics.
/// This codec does not register a host projection or send an N70.</summary>
public static class GuildDisplayEntityCn115
{
    public sealed record Entry(uint RawIdentity, byte[] Name, uint PackedFlags, ushort Auxiliary16);
    public const int IdentityOffset = 26;
    public const int MaximumNameBytes = 63;

    // Current server tail form has no extra modifier entries. The native
    // count-dependent variant must not silently reuse this form's offsets.
    internal static (int CreatureNameLength, int GuildOffset, int GuildNameLength) Layout(ReadOnlySpan<byte> tail)
    {
        if (tail.Length < TownSlayerEntityCn115.TailSize || tail[8] != 0)
            throw new InvalidDataException("Unsupported mode0 entity tail prefix");
        uint creature = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(35));
        if (creature >= 31) throw new InvalidDataException("Unrecognized creature name length");
        int guildOffset = 46 + (int)creature;
        if (guildOffset + 10 > tail.Length) throw new InvalidDataException("Missing mode0 guild display fields");
        uint guild = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(guildOffset));
        if (guild > MaximumNameBytes || tail.Length != TownSlayerEntityCn115.TailSize + (int)creature + (int)guild)
            throw new InvalidDataException("Unrecognized guild name or entity tail length");
        return ((int)creature, guildOffset, (int)guild);
    }

    public static Entry Read(ReadOnlySpan<byte> tail)
    {
        var layout = Layout(tail);
        int scalars = layout.GuildOffset + 4 + layout.GuildNameLength;
        return new Entry(BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(IdentityOffset)),
            tail.Slice(layout.GuildOffset + 4, layout.GuildNameLength).ToArray(),
            BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(scalars)),
            BinaryPrimitives.ReadUInt16LittleEndian(tail.Slice(scalars + 4)));
    }

    public static byte[] Apply(ReadOnlySpan<byte> tail, Entry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var layout = Layout(tail);
        if (entry.Name is null || entry.Name.Length > MaximumNameBytes || entry.Name.AsSpan().IndexOf((byte)0) >= 0)
            throw new ArgumentException("Guild display name exceeds native buffer or contains a terminator", nameof(entry));
        byte[] result = new byte[tail.Length - layout.GuildNameLength + entry.Name.Length];
        tail.Slice(0, layout.GuildOffset).CopyTo(result);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(IdentityOffset), entry.RawIdentity);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(layout.GuildOffset), (uint)entry.Name.Length);
        entry.Name.CopyTo(result, layout.GuildOffset + 4);
        int scalars = layout.GuildOffset + 4 + entry.Name.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(scalars), entry.PackedFlags);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(scalars + 4), entry.Auxiliary16);
        tail.Slice(layout.GuildOffset + 10 + layout.GuildNameLength).CopyTo(result.AsSpan(scalars + 6));
        return result;
    }
}
