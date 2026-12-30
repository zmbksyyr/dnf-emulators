using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class HolyEquipmentCn115
{
    public const ushort OpCode = 2474;
    public const ushort FailureCode = 19;

    // C2474 carries no selector. The non-empty receipt identity is local, not a wire field.
    public static byte[] ReceiptIdentity()
    {
        byte[] identity = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(identity, OpCode);
        return identity;
    }

    // Native result writer: the success-only 8-byte opaque field at +1 defaults to zero.
    public static byte[] Result(bool success)
    {
        byte[] body = new byte[16];
        if (success) body[0] = 1;
        else BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), FailureCode);
        return body;
    }
}
