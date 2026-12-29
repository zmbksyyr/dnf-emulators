using System.Buffers.Binary;

namespace Serve100.Protocol;

public readonly record struct LocalDailyAttendanceRequest(uint Action);

/// <summary>007D8060 writes 13 opaque stack bytes followed by a 32-bit button index.</summary>
public static class LocalDailyAttendancePackets
{
    public const int RequestLength=17;
    public static LocalDailyAttendanceRequest ReadRequest(ReadOnlySpan<byte> body)
    {
        // The older decoded capture includes seven trailing zero padding bytes.
        if(body.Length!=RequestLength&&(body.Length!=24||body[RequestLength..].IndexOfAnyExcept((byte)0)>=0))
            throw new ProtocolException("Invalid daily attendance request length");
        var action=BinaryPrimitives.ReadUInt32LittleEndian(body[13..]);
        if(action>1)
            throw new ProtocolException("Unsupported daily attendance request fields");
        return new(action);
    }
    public static byte[] ClaimAck()
    {
        // The only observed ACK is eight bytes with the success flag at byte 0.
        byte[] ack=new byte[8];ack[0]=1;return ack;
    }
}
