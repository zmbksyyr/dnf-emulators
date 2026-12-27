#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

/// <summary>
/// Wire codec for C422 / S422 (<c>ENUM_CMDPACKET_UPGRADE_INVENTORY</c>, <c>0x1A6</c>) and
/// NOTI 66 (<c>ENUM_NOTIPACKET_CERA_SPECIALITEM</c>, <c>subType = 0x000B</c>), verified against
/// <c>DNF(1).exe</c> (<c>0x143203490</c>, <c>0x144FE96E0</c>).
/// </summary>
public static class InventoryUpgradeCn115
{
    public const byte Category = 1;

    public const ushort Command = 422;

    // 422 % 14 == 2 (RC6-480-DFO, 16-byte block cipher).
    public const int WireBlockLength = 16;

    // NOTI 66 % 14 == 10 (XOR-32, 4-byte block cipher), matching PersonalStorageUpgradeCn115.
    public const byte NotificationCategory = 0;

    public const ushort NotificationOpCode = 66;

    public const ushort NotificationSubType = 0x000B;

    public const ushort ExpansionStep = 8;

    public const ushort MaxExpansion = 24;

    // Generic CMD failure error codes (aligned with PersonalCargoUpgradeTicketCn115).
    public const ushort ErrorInvalidItem = 0x11;
    public const ushort ErrorCannotUpgrade = 0x13;
    public const ushort ErrorInvalidState = 0x5f;

    public sealed record Request(ushort TicketSlot);

    public static Request Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length != WireBlockLength)
        {
            throw new InvalidDataException("Invalid C422 inventory upgrade request length");
        }
        if (body.Slice(2).IndexOfAnyExcept((byte)0) >= 0)
        {
            throw new InvalidDataException("Invalid trailing bytes in C422 inventory upgrade request");
        }
        ushort ticketSlot = BinaryPrimitives.ReadUInt16LittleEndian(body);
        if (ticketSlot > short.MaxValue)
        {
            throw new InvalidDataException("Invalid C422 ticket slot");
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

    /// <summary>
    /// Builds the 4-byte NOTI 66 (<c>subType = 0x000B</c>) payload carrying total expanded slots
    /// (<c>8</c>, <c>16</c>, or <c>24</c>; the client derives tier via <c>expandSlotCount &gt;&gt; 3</c>).
    /// </summary>
    public static byte[] BuildNotification(ushort expandSlotCount)
    {
        if (expandSlotCount is not (8 or 16 or 24))
        {
            throw new InvalidDataException("Invalid inventory expansion capacity");
        }
        byte[] body = new byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(body, NotificationSubType);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), expandSlotCount);
        return body;
    }
}
