// DNF100 (37.8) wire framing, derived from measured client/server captures.
// Server -> client: 16-byte header. Client -> server: 13-byte header.
// Both carry the opcode as little-endian u16 at offset 1 and a total length
// as little-endian u32 at offset 3. Length includes the header itself.

namespace DnfServer.Protocol;

public static class WireFrame
{
    public const int ServerHeaderSize = 16;
    public const int ClientHeaderSize = 13;

    // Encode a server -> client frame. total = header + body.
    // Byte 0 is the frame type: 0 for most packets, 1 for the login-phase
    // packets (op1554 prelogin reply, the 72B op1, op4, op1715, ...).
    public static byte[] EncodeServer(ushort opcode, ReadOnlySpan<byte> body, byte type = 0)
    {
        byte[] frame = new byte[ServerHeaderSize + body.Length];
        frame[0] = type;
        WriteUInt16LE(frame, 1, opcode);
        WriteUInt32LE(frame, 3, (uint)frame.Length);
        // bytes 7..15 stay zero
        body.CopyTo(frame.AsSpan(ServerHeaderSize));
        return frame;
    }

    // Parse a 13-byte client -> server header into opcode + total length.
    public static bool TryDecodeClientHeader(ReadOnlySpan<byte> header, out ushort opcode, out uint totalLength)
    {
        opcode = 0;
        totalLength = 0;
        if (header.Length < ClientHeaderSize)
            return false;
        opcode = ReadUInt16LE(header, 1);
        totalLength = ReadUInt32LE(header, 3);
        return totalLength >= ClientHeaderSize;
    }

    // Try to parse one client -> server frame from a stream buffer.
    // Returns false when the buffer does not yet hold a complete frame.
    // On success, `consumed` is the frame length (header + body).
    public static bool TryDecodeClient(ReadOnlySpan<byte> buffer, out ushort opcode, out byte[] body, out int consumed)
    {
        opcode = 0;
        body = Array.Empty<byte>();
        consumed = 0;
        if (buffer.Length < ClientHeaderSize)
            return false;
        uint total = ReadUInt32LE(buffer, 3);
        if (total < ClientHeaderSize || total > 1_048_576)
            return false;
        if (buffer.Length < (int)total)
            return false;
        opcode = ReadUInt16LE(buffer, 1);
        body = buffer.Slice(ClientHeaderSize, (int)total - ClientHeaderSize).ToArray();
        consumed = (int)total;
        return true;
    }

    public static ushort ReadUInt16LE(ReadOnlySpan<byte> buf, int offset)
        => (ushort)(buf[offset] | (buf[offset + 1] << 8));

    public static uint ReadUInt32LE(ReadOnlySpan<byte> buf, int offset)
        => (uint)(buf[offset] | (buf[offset + 1] << 8) | (buf[offset + 2] << 16) | (buf[offset + 3] << 24));

    public static void WriteUInt16LE(Span<byte> buf, int offset, ushort value)
    {
        buf[offset] = (byte)(value & 0xFF);
        buf[offset + 1] = (byte)((value >> 8) & 0xFF);
    }

    public static void WriteUInt32LE(Span<byte> buf, int offset, uint value)
    {
        buf[offset] = (byte)(value & 0xFF);
        buf[offset + 1] = (byte)((value >> 8) & 0xFF);
        buf[offset + 2] = (byte)((value >> 16) & 0xFF);
        buf[offset + 3] = (byte)((value >> 24) & 0xFF);
    }
}
