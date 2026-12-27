using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class MichaelaEquipmentUpgradeCn115
{
    public const ushort OpCode = 2473;

    public sealed record Request(byte Prefix, int Space, short Slot, int Type, uint ItemId);

    public static Request Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length != 16)
        {
            throw new InvalidDataException("Invalid Michaela request length");
        }
        byte prefix = body[0];
        int space = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1));
        short slot = BinaryPrimitives.ReadInt16LittleEndian(body.Slice(5));
        int type = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(7));
        uint itemId = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(11));
        if ((space != 0 && space != 3) || (space == 0 && slot < 9) || (space == 3 && slot < 0) || type < 1 || type > 4)
        {
            throw new InvalidDataException("Invalid Michaela upgrade target or type");
        }
        return new Request(prefix, space, slot, type, itemId);
    }

    public static byte[] Identity(Request request)
    {
        byte[] body = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1), request.Space);
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(5), request.Slot);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(7), request.Type);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(11), request.ItemId);
        return body;
    }

    public static byte[] Success()
    {
        byte[] body = new byte[16];
        body[0] = 1;
        return body;
    }

    public static byte[] Failure(ushort error = 19)
    {
        byte[] body = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), error);
        return body;
    }
}
