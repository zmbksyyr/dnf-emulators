using System;
using System.Buffers.Binary;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Pinned 56.2.17.0 command handler 144F992B0 reads u32 balance and u8
/// profession after its success flag. Abandoning the profession projects zero.
/// </summary>
public static class Cn115ExpertJobAbandonWire
{
    public static byte[] Success(uint gold)
    {
        byte[] body = new byte[6];
        body[0] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1, 4), gold);
        body[5] = 0;
        return body;
    }
}