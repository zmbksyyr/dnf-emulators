// Channel selector (port 7001) framing.
// 11-byte header: [classification u8][msg_no u8][sLength u32 LE][check_sum u32 LE][ack u8].
// sLength = 11 + body length. Server replies use classification 124, check_sum 0, ack 1.
// Proven by the working 11-16 server (ChannelPacketHeader) and the DeepSeek selector.

namespace DnfServer.Protocol;

public static class ChannelFrame
{
    public const int HeaderSize = 11;
    public const byte ServerClassification = 124;

    public static byte[] Encode(byte msgNo, ReadOnlySpan<byte> body)
    {
        byte[] frame = new byte[HeaderSize + body.Length];
        frame[0] = ServerClassification;
        frame[1] = msgNo;
        WireFrame.WriteUInt32LE(frame, 2, (uint)frame.Length);
        WireFrame.WriteUInt32LE(frame, 6, 0);
        frame[10] = 1;
        body.CopyTo(frame.AsSpan(HeaderSize));
        return frame;
    }

    // Parse one header from a buffer. Returns false when fewer than 11 bytes are present.
    public static bool TryParseHeader(ReadOnlySpan<byte> buffer, out byte classification, out byte msgNo, out uint totalLength, out uint checkSum, out byte ack)
    {
        classification = 0;
        msgNo = 0;
        totalLength = 0;
        checkSum = 0;
        ack = 0;
        if (buffer.Length < HeaderSize)
            return false;
        classification = buffer[0];
        msgNo = buffer[1];
        totalLength = WireFrame.ReadUInt32LE(buffer, 2);
        checkSum = WireFrame.ReadUInt32LE(buffer, 6);
        ack = buffer[10];
        return true;
    }
}
