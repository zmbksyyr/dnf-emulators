using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

/// <summary>CN115 type26. Native C632 has no payload and S555 reads uint32 plus one byte.</summary>
public static class FatigueUseRewardCn115
{
    public const ushort ClaimOpCode = 632;
    public const ushort StateOpCode = 555;

    public static void Parse(ReadOnlySpan<byte> body)
    {
        if (!body.IsEmpty) throw new InvalidDataException("Fatigue reward request must be empty");
    }

    public static byte[] State(uint used, bool available)
    {
        var body = new byte[5];
        BinaryPrimitives.WriteUInt32LittleEndian(body, used);
        body[4] = available ? (byte)1 : (byte)0;
        return body;
    }

    // Native ACK reads the standard success byte and the failure ushort only on failure.
    // [SERVER_POLICY] Zero is used for local policy rejection; legacy mapped errors refer to a different event.
    public static byte[] Result(bool success) => success ? new byte[] { 1 } : new byte[] { 0, 0, 0 };
}
