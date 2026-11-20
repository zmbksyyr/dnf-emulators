// Op1 (channel info) packet builders, from the measured wire format.
// Op1 (392B, type 0) is a protobuf message sent on connect:
//   field 2 varint = 1
//   field 3 bytes  = 334-byte session key material (random per session)
//   field 4 bytes  = channel name (ASCII)
//   field 6 varint = seed
//   field 7 varint = groupId
//   field 8 varint = channelId
//   field 11 varint = server unix time
//   field 30004 varint = 1960 (current client ENUM_CMDPACKET_END)
//   field 30005 varint = 2170 (current client ENUM_NOTIPACKET_END)
// The frame is a 20-byte header ([0]=0, [1:3]=opcode 1, [3:7]=total,
// [7:16]=zeros, [16:20]=body length) + the protobuf body.
// In plaintext mode the body is sent as-is (no XOR+rotate obfuscation).
// Op1 (72B, type 1) is the login-channel packet: [1][18][22][123]
// [u32 ipLen][ip ASCII][zeros]. The 123 field is the account id the
// client connected with (0 when unknown); the IP is the game server IP.

using System.Security.Cryptography;
using System.Text;

namespace DnfServer.Protocol;

public static class ChannelInfoPacket
{
    public const int KeyMaterialLength = 334;

    public static byte[] NewKeyMaterial()
        => RandomNumberGenerator.GetBytes(KeyMaterialLength);

    // Build the 392B op1 (type 0) frame.
    public static byte[] BuildOp1(string channelName, uint seed, byte[] keyMaterial, uint groupId, byte channelId, ulong serverUnixTime)
    {
        if (keyMaterial.Length != KeyMaterialLength)
            throw new ArgumentException("Key material must be exactly 334 bytes.", nameof(keyMaterial));
        byte[] body = BuildBody(channelName, seed, keyMaterial, groupId, channelId, serverUnixTime);
        byte[] frame = new byte[20 + body.Length];
        frame[0] = 0;
        WireFrame.WriteUInt16LE(frame, 1, Opcodes.LoginHello);
        WireFrame.WriteUInt32LE(frame, 3, (uint)frame.Length);
        WireFrame.WriteUInt32LE(frame, 16, (uint)body.Length);
        body.CopyTo(frame, 20);
        return frame;
    }

    private static byte[] BuildBody(string channelName, uint seed, byte[] keyMaterial, uint groupId, byte channelId, ulong serverUnixTime)
    {
        using var ms = new MemoryStream();
        WriteVarintField(ms, 2, 1);
        WriteBytesField(ms, 3, keyMaterial);
        WriteBytesField(ms, 4, Encoding.ASCII.GetBytes(channelName));
        WriteVarintField(ms, 6, seed);
        WriteVarintField(ms, 7, groupId);
        WriteVarintField(ms, 8, channelId);
        WriteVarintField(ms, 11, serverUnixTime);
        WriteVarintField(ms, 30004, 1960);
        WriteVarintField(ms, 30005, 2170);
        return ms.ToArray();
    }

    // Build the 72B op1 (type 1) frame.
    public static byte[] BuildOp1LoginChannel(int accountId, string gameIp)
    {
        byte[] ip = Encoding.ASCII.GetBytes(gameIp);
        byte[] body = new byte[56];
        body[0] = 1;
        WireFrame.WriteUInt16LE(body, 1, 18);
        WireFrame.WriteUInt16LE(body, 3, 22);
        WireFrame.WriteUInt32LE(body, 5, (uint)accountId);
        WireFrame.WriteUInt32LE(body, 9, (uint)ip.Length);
        ip.CopyTo(body, 13);
        return WireFrame.EncodeServer(Opcodes.LoginHello, body, type: 1);
    }

    private static void WriteVarintField(Stream stream, uint fieldNumber, ulong value)
    {
        WriteVarint(stream, fieldNumber << 3);
        WriteVarint(stream, value);
    }

    private static void WriteBytesField(Stream stream, uint fieldNumber, byte[] value)
    {
        WriteVarint(stream, (fieldNumber << 3) | 2);
        WriteVarint(stream, (ulong)value.Length);
        stream.Write(value, 0, value.Length);
    }

    private static void WriteVarint(Stream stream, ulong value)
    {
        while (value >= 128)
        {
            stream.WriteByte((byte)((value & 0x7F) | 0x80));
            value >>= 7;
        }
        stream.WriteByte((byte)value);
    }
}

