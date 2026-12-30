using System;
using System.Buffers.Binary;

namespace DNF115CN.Game.Protocol;

/// <summary>Fixed native sender 03115da3..03115e67 and 03115ed0. No invented seven-byte format.</summary>
public static class Cn115ExpertShopWire
{
    public const ushort Open = 590;
    public const ushort Query = 591;
    public const ushort Close = 592;
    // Both native bodies occupy exactly one 16-byte cipher block (590=RC6, 592=AES).
    public const int EncryptedBodyLength = 16;
    public sealed record OpenRequest(ExpertJobCn115 Job, byte Level, uint Charge, ushort X, ushort Y, ushort NativeValue);
    public static bool TryOpen(ReadOnlySpan<byte> plain, out OpenRequest request)
    {
        request = null!;
        if (plain.Length != EncryptedBodyLength || plain[0] is not (0 or 3)) return false;
        uint n = BinaryPrimitives.ReadUInt32LittleEndian(plain[1..]);
        // The source is a single byte followed by three zero bytes, not an arbitrary name.
        if (n > 1 || plain.Length < 15 + n) return false;
        int end = checked(15 + (int)n);
        if (plain[end..].IndexOfAnyExcept((byte)0) >= 0) return false;
        byte level = n == 0 ? (byte)0 : plain[5];
        if (n != 0 && level == 0) return false;
        int at = 5 + (int)n;
        request = new(plain[0] == 0 ? ExpertJobCn115.Extraction : ExpertJobCn115.Enchant, level,
            BinaryPrimitives.ReadUInt32LittleEndian(plain[at..]), BinaryPrimitives.ReadUInt16LittleEndian(plain[(at+4)..]),
            BinaryPrimitives.ReadUInt16LittleEndian(plain[(at+6)..]), BinaryPrimitives.ReadUInt16LittleEndian(plain[(at+8)..]));
        return true;
    }
    public static bool TryClose(ReadOnlySpan<byte> plain, out byte value)
    {
        value = 0;
        if (plain.Length != EncryptedBodyLength || plain[1..].IndexOfAnyExcept((byte)0) >= 0) return false;
        value = plain[0]; return true;
    }
    public static byte[] Success() => new byte[] { 1 };
    public static byte[] Failure() => new byte[] { 0, 1, 0 };
    /// <summary>Native 03113996 sends one entity key, never a database character ID.</summary>
    public static bool TryQuery(ReadOnlySpan<byte> plain, out ushort entity)
    {
        entity = 0;
        if (plain.Length != EncryptedBodyLength || plain[2..].IndexOfAnyExcept((byte)0) >= 0) return false;
        entity = BinaryPrimitives.ReadUInt16LittleEndian(plain);
        return entity != 0;
    }
    /// <summary>Actual alt/C591 callback 04f91ec0; kinds are not the profession enum.</summary>
    public static byte[] QuerySuccess(ExpertShopStateCn115 state, ushort entity)
    {
        if (!state.Open || state.Durability <= 0 || entity == 0) throw new ArgumentException("Inactive expert shop");
        if (state.Job == ExpertJobCn115.Extraction)
        {
            byte[] body = new byte[11]; body[0] = 1; body[1] = 0; body[2] = state.Level;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(3), state.Charge);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(7), checked((uint)state.Durability));
            return body;
        }
        if (state.Job == ExpertJobCn115.Enchant)
        {
            byte[] body = new byte[8]; body[0] = 1; body[1] = 3;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), entity);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), checked((uint)state.Durability));
            return body;
        }
        throw new ArgumentException("Unverified native expert query kind");
    }
    public static byte[] Identity(OpenRequest r)
    {
        byte[] p = new byte[12];p[0]=(byte)r.Job;p[1]=r.Level;BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(2),r.Charge);
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(6),r.X);BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(8),r.Y);
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(10),r.NativeValue);return p;
    }
}
