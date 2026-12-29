using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// N2 mode0 -> 1438F09B0 -> 1438EBD20: u8 profession + u32 experience.
/// This is the profile read by 1453293A0, distinct from the N205 state.
/// Only the existing no-extra-modifiers entity form is accepted.
/// </summary>
public static class Cn115ExpertJobProfileWire
{
    public static int Offset(ReadOnlySpan<byte> tail)
    {
        if (tail.Length < 261 || tail[8] != 0)
            throw new InvalidDataException("Unsupported expert-job profile tail prefix");
        uint creature = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(35, 4));
        if (creature >= 31) throw new InvalidDataException("Invalid creature name length");
        int guildOffset = checked(46 + (int)creature);
        uint guild = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(guildOffset, 4));
        if (guild > 63 || tail.Length != 261 + creature + guild)
            throw new InvalidDataException("Invalid expert-job profile tail layout");
        // guild string (4+G), u32+u16 (6), u32 (4), three u8 (3).
        return checked(guildOffset + 17 + (int)guild);
    }

    public static (byte Job, uint Experience) Read(ReadOnlySpan<byte> tail)
    {
        int offset = Offset(tail);
        return (tail[offset], BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(offset + 1, 4)));
    }

    public static byte[] Project(ReadOnlySpan<byte> tail, byte job, long experience)
    {
        if (job > 4 || experience < 0 || experience > uint.MaxValue || (job == 0 && experience != 0))
            throw new ArgumentOutOfRangeException(nameof(job), "Invalid supported expert-job profile");
        int offset = Offset(tail);
        byte[] result = tail.ToArray();
        result[offset] = job;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset + 1, 4), checked((uint)experience));
        return result;
    }
}
