using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Decodes the native CN110 Paradox-cell request.  The three coordinates are
/// network-order Int32 values; treating them as little-endian turns region 3
/// into 0x03000000 and rejects every playable cell.
/// </summary>
public static class Cn110ParadoxNativeEntryR1737
{
    public readonly record struct Request(int Region, int Row, int Column);

    public static Request Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length != 16 || body[12..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("Paradox native entry expects 12 network-order bytes and zero padding");

        return new Request(
            BinaryPrimitives.ReadInt32BigEndian(body),
            BinaryPrimitives.ReadInt32BigEndian(body[4..]),
            BinaryPrimitives.ReadInt32BigEndian(body[8..]));
    }
}
