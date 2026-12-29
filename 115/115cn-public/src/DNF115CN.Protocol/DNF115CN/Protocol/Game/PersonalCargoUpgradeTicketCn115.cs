#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

/// <summary>
/// Wire codec for C400 / S400 (<c>ENUM_CMDPACKET_UPGRADE_CARGO</c>), verified against
/// <c>DNF(1).exe</c> (<c>0x144051350</c>, <c>0x1440513d0</c>, <c>0x14407d2c0</c>,
/// <c>0x14407cc60</c>, <c>0x144fb8000</c>).
/// </summary>
public static class PersonalCargoUpgradeTicketCn115
{
    public const byte Category = 1;

    public const ushort Command = 400;

    public const int WireBlockLength = 16;

    // Client-handled S400 failure error codes (DNF(1).exe @ 0x144fb8000):
    public const ushort ErrorInvalidItem = 0x11;     // string 0xa4f2
    public const ushort ErrorCannotUpgrade = 0x13;   // string 0x562b (already max / cannot upgrade)
    public const ushort ErrorInvalidState = 0x5f;    // string 0x102ed
    public const ushort ErrorLocked = 0x88;          // string 0x8998
    public const ushort ErrorRestricted = 0xd9;      // string 0x17d78b85

    public sealed record Request(ushort TicketSlot);

    public static Request Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length is not (8 or WireBlockLength))
        {
            throw new InvalidDataException("Invalid C400 personal cargo upgrade request length");
        }
        if (body.Slice(2).IndexOfAnyExcept((byte)0) >= 0)
        {
            throw new InvalidDataException("Invalid trailing bytes in C400 personal cargo upgrade request");
        }
        ushort ticketSlot = BinaryPrimitives.ReadUInt16LittleEndian(body);
        if (ticketSlot > short.MaxValue)
        {
            throw new InvalidDataException("Invalid C400 ticket slot");
        }
        return new Request(ticketSlot);
    }

    public static byte[] BuildRequest(ushort ticketSlot)
    {
        if (ticketSlot > short.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(ticketSlot));
        }
        byte[] body = new byte[WireBlockLength];
        BinaryPrimitives.WriteUInt16LittleEndian(body, ticketSlot);
        return body;
    }

    public static byte[] Success()
    {
        byte[] body = new byte[WireBlockLength];
        body[0] = 1;
        return body;
    }

    public static byte[] Failure(ushort error = ErrorCannotUpgrade)
    {
        if (error == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(error), "Failure error code must be non-zero");
        }
        byte[] body = new byte[WireBlockLength];
        body[0] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), error);
        return body;
    }
}
