#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

/// <summary>
/// Wire codec for C549 / S549 (<c>ENUM_CMDPACKET_CARGO_TRANSPORT_ITEM</c>), verified against
/// <c>DNF(1).exe</c> v56.2.17.0 (C2S: <c>0x140c91680</c> / <c>0x147289bc0</c>, S2C: <c>sub_140c8da00</c>).
/// </summary>
public static class CargoTransportCn115
{
    public const byte Category = 1;

    public const ushort OpCode = 549;

    public const int PayloadLength = 9;

    public const int WireBlockLength = 16;

    // Client-handled S549 failure error codes (DNF(1).exe @ sub_140c8da00):
    // 0, 4, 7, 17, 19, 21, 22, 127, 214, 270, 445.
    public const ushort ErrorGeneric = 0;
    public const ushort ErrorInvalidState = 4;
    public const ushort ErrorUnavailable = 7;
    public const ushort ErrorInvalidItem = 17;
    public const ushort ErrorCannotTransport = 19;
    public const ushort ErrorInvalidSlot = 21;
    public const ushort ErrorAccountCargoFull = 22;
    public const ushort ErrorRestricted = 127;
    public const ushort ErrorTradeBlocked = 214;
    public const ushort ErrorStorageNotOpen = 270;
    public const ushort ErrorSpecialBlocked = 445;

    public sealed record Request(
        ushort StoneSlot,
        ushort TargetSlot,
        byte TargetSpace,
        uint TargetItemId);

    public static Request Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length is not (PayloadLength or WireBlockLength))
        {
            throw new InvalidDataException("C549 cargo transport request requires 9 bytes (or 16-byte padded block)");
        }
        ushort stoneSlot = BinaryPrimitives.ReadUInt16LittleEndian(body);
        ushort targetSlot = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2));
        byte targetSpace = body[4];
        uint targetItemId = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5));
        if (stoneSlot > short.MaxValue || targetSlot > short.MaxValue)
        {
            throw new InvalidDataException("Invalid C549 cargo transport slot");
        }
        if (targetItemId == 0 || targetItemId > int.MaxValue)
        {
            throw new InvalidDataException("Invalid C549 cargo transport target item id");
        }
        return new Request(stoneSlot, targetSlot, targetSpace, targetItemId);
    }

    public static byte[] BuildRequest(Request request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return BuildRequest(request.StoneSlot, request.TargetSlot, request.TargetSpace, request.TargetItemId);
    }

    public static byte[] BuildRequest(ushort stoneSlot, ushort targetSlot, byte targetSpace, uint targetItemId)
    {
        if (stoneSlot > short.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(stoneSlot));
        }
        if (targetSlot > short.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(targetSlot));
        }
        if (targetItemId == 0 || targetItemId > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(targetItemId));
        }
        byte[] body = new byte[WireBlockLength];
        BinaryPrimitives.WriteUInt16LittleEndian(body, stoneSlot);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), targetSlot);
        body[4] = targetSpace;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(5), targetItemId);
        return body;
    }

    public static byte[] Success(
        ushort stoneSlot,
        ushort sourceSlot,
        short stoneRemainCount,
        ushort dstAccountCargoSlot,
        byte targetSpace)
    {
        if (stoneSlot > short.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(stoneSlot));
        }
        if (sourceSlot > short.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceSlot));
        }
        if (stoneRemainCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(stoneRemainCount));
        }
        if (dstAccountCargoSlot > short.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(dstAccountCargoSlot));
        }
        byte[] body = new byte[WireBlockLength];
        body[0] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), stoneSlot);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(3), sourceSlot);
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(5), stoneRemainCount);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(7), dstAccountCargoSlot);
        body[9] = targetSpace;
        return body;
    }

    public static byte[] Failure(ushort error = ErrorCannotTransport)
    {
        byte[] body = new byte[WireBlockLength];
        body[0] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), error);
        return body;
    }
}
