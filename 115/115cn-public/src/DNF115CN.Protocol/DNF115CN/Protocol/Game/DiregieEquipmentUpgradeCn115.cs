using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class DiregieEquipmentUpgradeCn115
{
    public const ushort OpCode = 2364;

    public sealed record Request(uint Field0, byte Space, ushort Slot, byte Mode);

    public static Request Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length != 16)
        {
            throw new InvalidDataException("Invalid Diregie request length");
        }
        uint field0 = BinaryPrimitives.ReadUInt32LittleEndian(body);
        uint space = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4));
        uint slot = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(8));
        uint mode = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(12));
        if ((space != 0 && space != 3) || slot > 0x7fff || mode < 1 || mode > 5)
        {
            throw new InvalidDataException("Invalid Diregie upgrade target or mode");
        }
        return new Request(field0, (byte)space, (ushort)slot, (byte)mode);
    }

    public static byte[] Identity(Request request)
    {
        byte[] body = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(body, request.Field0);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), request.Space);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), request.Slot);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(12), request.Mode);
        return body;
    }

    public static byte[] Success()
    {
        return new byte[1] { 1 };
    }

    public static byte[] Failure(ushort error = 19)
    {
        byte[] body = new byte[3];
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), error);
        return body;
    }
}
