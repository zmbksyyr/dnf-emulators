#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

/// <summary>
/// Wire codec for C410 / S410 (<c>ENUM_CMDPACKET_REQUEST_EVENT_SERVER_LEVEL_UP</c>, <c>0x19a</c>),
/// used by <c>[level up ticket]</c> (action 39) items. Verified against <c>DNF(1).exe</c> v56.2.17.0
/// (<c>sub_144065bb0</c> C2S, <c>sub_144faa410</c> S2C).
/// </summary>
public static class LevelUpTicketCn115
{
    public const byte Category = 1;

    public const ushort Command = 410;

    public const ushort OpCode = Command;

    public const int RequestPayloadLength = 3;

    public const int WireBlockLength = 16;

    // Client-handled S410 failure error codes (DNF(1).exe sub_144faa410: 3, 17, 22, 23, 95, 99):
    public const ushort ErrorSystem = 3;            // 0x03
    public const ushort ErrorInvalidItem = 17;      // 0x11
    public const ushort ErrorConditionNotMet = 22;  // 0x16
    public const ushort ErrorCannotUse = 23;        // 0x17
    public const ushort ErrorInvalidState = 95;     // 0x5f
    public const ushort ErrorRestricted = 99;       // 0x63

    public sealed record Request(ushort TicketSlot, byte TicketSpace);

    public sealed record Response(
        bool Succeeded,
        ushort ErrorCode,
        ushort TicketSlot,
        byte TicketSpace,
        long GainedExp,
        ushort GainedSp,
        ushort GainedTp);

    public static Request Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length is not (RequestPayloadLength or 8 or WireBlockLength))
        {
            throw new InvalidDataException($"Invalid C410 level-up ticket request length {body.Length}");
        }
        if (body.Length > RequestPayloadLength && body.Slice(RequestPayloadLength).IndexOfAnyExcept((byte)0) >= 0)
        {
            throw new InvalidDataException("Invalid trailing bytes in C410 level-up ticket request");
        }
        ushort ticketSlot = BinaryPrimitives.ReadUInt16LittleEndian(body);
        byte ticketSpace = body[2];
        if (ticketSlot > short.MaxValue)
        {
            throw new InvalidDataException($"Invalid C410 level-up ticket slot {ticketSlot}");
        }
        return new Request(ticketSlot, ticketSpace);
    }

    public static byte[] BuildRequest(ushort ticketSlot, byte ticketSpace = 0)
    {
        if (ticketSlot > short.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(ticketSlot));
        }
        byte[] body = new byte[WireBlockLength];
        BinaryPrimitives.WriteUInt16LittleEndian(body, ticketSlot);
        body[2] = ticketSpace;
        return body;
    }

    public static byte[] Success(
        ushort ticketSlot,
        byte ticketSpace,
        long gainedExp,
        ushort gainedSp,
        ushort gainedTp = 0)
    {
        if (ticketSlot > short.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(ticketSlot));
        }
        ArgumentOutOfRangeException.ThrowIfNegative(gainedExp);
        byte[] body = new byte[WireBlockLength];
        body[0] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), ticketSlot);
        body[3] = ticketSpace;
        BinaryPrimitives.WriteInt64LittleEndian(body.AsSpan(4), gainedExp);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(12), gainedSp);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(14), gainedTp);
        return body;
    }

    public static byte[] Failure(ushort errorCode = ErrorCannotUse)
    {
        if (errorCode == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(errorCode), "Failure error code must be non-zero");
        }
        byte[] body = new byte[WireBlockLength];
        body[0] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), errorCode);
        return body;
    }

    public static Response ParseResponse(ReadOnlySpan<byte> body)
    {
        if (body.Length != WireBlockLength)
        {
            throw new InvalidDataException($"Invalid S410 level-up ticket response length {body.Length}");
        }
        if (body[0] == 1)
        {
            ushort ticketSlot = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(1));
            byte ticketSpace = body[3];
            long gainedExp = BinaryPrimitives.ReadInt64LittleEndian(body.Slice(4));
            ushort gainedSp = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(12));
            ushort gainedTp = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(14));
            if (ticketSlot > short.MaxValue || gainedExp < 0)
            {
                throw new InvalidDataException("Invalid S410 level-up ticket success payload");
            }
            return new Response(true, 0, ticketSlot, ticketSpace, gainedExp, gainedSp, gainedTp);
        }
        if (body[0] == 0)
        {
            ushort errorCode = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(1));
            return new Response(false, errorCode, 0, 0, 0, 0, 0);
        }
        throw new InvalidDataException($"Invalid S410 level-up ticket status byte {body[0]}");
    }
}
