#nullable enable
using System;
using System.Buffers.Binary;

namespace DNF115CN.Game.Protocol;

// Recovered contract: native 1.1.0 RVA 0x11317d7/0x11317eb and
// the isolated 20261102-182748 capture. No local-owner admission policy.
public static class Cn110TownMotion
{
    public readonly record struct Motion(ushort X, ushort Y, byte Action, ushort Speed);

    public static bool TryRead(ReadOnlySpan<byte> body, out Motion motion)
    {
        motion = default;
        if (body.Length != 8) return false;
        motion = new(BinaryPrimitives.ReadUInt16LittleEndian(body),
            BinaryPrimitives.ReadUInt16LittleEndian(body[2..]), body[4],
            BinaryPrimitives.ReadUInt16LittleEndian(body[5..]));
        return true;
    }

    public static byte[] Notify(ushort actor, Motion motion)
    {
        byte[] body = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(body, actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), motion.X);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), motion.Y);
        body[6] = motion.Action;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(7), motion.Speed);
        return body;
    }
}
