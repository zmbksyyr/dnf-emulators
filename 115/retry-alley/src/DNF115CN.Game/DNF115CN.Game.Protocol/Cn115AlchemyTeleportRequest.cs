using System;
using System.Buffers.Binary;
using System.IO;
namespace DNF115CN.Game.Protocol;

/// <summary>56.2.17.0 teleport-potion selection. Native dispatcher 0x146F03BE0 writes C462.</summary>
public sealed record Cn115AlchemyTeleportRequest(uint Town, byte Area, ushort X, ushort Y)
{
    public const ushort OpCode = 462;
    public const int BodyLength = 18;
    public static Cn115AlchemyTeleportRequest Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length != 24 || body[18..].IndexOfAnyExcept((byte)0) >= 0
            || BinaryPrimitives.ReadInt32LittleEndian(body) != -1
            || BinaryPrimitives.ReadInt32LittleEndian(body[4..]) != -1 || body[17] != 5)
            throw new InvalidDataException("Unsupported C462 teleport-potion request");
        return new(BinaryPrimitives.ReadUInt32LittleEndian(body[8..]), body[12],
            BinaryPrimitives.ReadUInt16LittleEndian(body[13..]), BinaryPrimitives.ReadUInt16LittleEndian(body[15..]));
    }
    public byte[] Body()
    {
        var body = new byte[24];
        BinaryPrimitives.WriteInt32LittleEndian(body, -1);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4), -1);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), Town);
        body[12] = Area;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(13), X);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(15), Y);
        body[17] = 5;
        return body;
    }
}
