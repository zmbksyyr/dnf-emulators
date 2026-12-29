using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class CreatureEggCn115
{
    public const ushort Command = 102;
    public const ushort Rejected = 1;

    public sealed record Request(byte Space, short Slot);

    public static Request Parse(ReadOnlySpan<byte> body)
    {
        // Live C2S fixture is 07 01 00, padded to one 16-byte cipher block.
        if ((body.Length != 3 && body.Length != 16)
            || body[0] != 7 || body.Slice(3).IndexOfAnyExcept((byte)0) >= 0)
        {
            throw new InvalidDataException("Unsupported C102 creature egg request");
        }
        ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(1));
        if (slot > short.MaxValue)
        {
            throw new InvalidDataException("Invalid C102 creature egg slot");
        }
        return new Request(body[0], (short)slot);
    }

    public static byte[] ToEggUseIdentity(Request request)
    {
        if (request.Space != 7 || request.Slot < 0)
        {
            throw new InvalidDataException("Invalid C102 creature egg source");
        }
        byte[] body = new byte[80];
        BinaryPrimitives.WriteInt16LittleEndian(body, request.Slot);
        body[2] = request.Space;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(7), 125);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(63), 1);
        return body;
    }

    public static byte[] Result(ushort error = 0)
    {
        // CORE_CMD provides the flag/error to callback 144F9C1E0; that callback
        // requests no trailing payload fields on either branch.
        byte[] body = new byte[8];
        body[0] = error == 0 ? (byte)1 : (byte)0;
        if (error != 0)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), error);
        }
        return body;
    }
}
