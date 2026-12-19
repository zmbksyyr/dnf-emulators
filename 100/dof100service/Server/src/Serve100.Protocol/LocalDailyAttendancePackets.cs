using System.Buffers.Binary;

namespace Serve100.Protocol;

public readonly record struct LocalDailyAttendanceRequest(uint Action);

/// <summary>Daily attendance event 2586 C1/1877 first-day claim and its observed acknowledgement.</summary>
public static class LocalDailyAttendancePackets
{
    public const int RequestLength=24;
    public const uint FirstDayClaim=13;
    public static LocalDailyAttendanceRequest ReadRequest(ReadOnlySpan<byte> body)
    {
        if(body.Length!=RequestLength)
            throw new ProtocolException("Daily attendance request must contain exactly 24 bytes");
        if(body[..8].IndexOfAnyExcept((byte)0)>=0 || body[12..].IndexOfAnyExcept((byte)0)>=0
            || BinaryPrimitives.ReadUInt32LittleEndian(body[8..])!=FirstDayClaim)
            throw new ProtocolException("Unsupported daily attendance request fields");
        return new(FirstDayClaim);
    }
    public static byte[] ClaimAck()
    {
        // The only observed ACK is eight bytes with the success flag at byte 0.
        byte[] ack=new byte[8];ack[0]=1;return ack;
    }
}
