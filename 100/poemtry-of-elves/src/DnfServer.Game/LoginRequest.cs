// C2S op1 (initial LOGIN) request parsing.
// Body layout (each blob is [u32 LE length][bytes]):
//   account blob: Mid, ASCII digits, 1-10 chars
//   unknown byte
//   game signature blob: the launcher's hex token (32 chars)
//   website byte
//   numeric blob
//   TenBount blob: 512 bytes
//   version front u32 (37008), version back u32 (13000),
//   packed version u32 (370801300)
//   server group u16, opaque vector count byte, count*4 bytes, final flag byte
// The delegate client sends a bare body (no 8-byte alignment padding).
// Only the Mid is required for admission; the rest is parsed for
// diagnostics and version logging, not strict validation.

using System.Text;

namespace DnfServer.Game;

public sealed record LoginRequest(
    string MidText,
    string GameSignature,
    byte WebSite,
    uint VersionFront,
    uint VersionBack,
    uint PackedVersion,
    ushort ServerGroup)
{
    public static LoginRequest Parse(byte[] body)
    {
        if (body.Length == 0 || body.Length > 1048563)
            throw new InvalidDataException("Invalid LOGIN body size.");
        int offset = 0;
        string mid = ReadBlobAscii(body, ref offset, "account", 1, 30);
        foreach (char c in mid)
        {
            if (c < 0x21 || c > 0x7e)
                throw new InvalidDataException("LOGIN account is not printable ASCII.");
        }
        offset += 1; // unknown byte
        string signature = ReadBlobAscii(body, ref offset, "game signature", 0, 64);
        byte webSite = ReadByte(body, ref offset);
        _ = ReadBlob(body, ref offset, "numeric blob");
        byte[] tenBount = ReadBlob(body, ref offset, "TenBount blob");
        if (tenBount.Length != 512)
            throw new InvalidDataException("LOGIN TenBount blob must be 512 bytes.");
        uint versionFront = ReadUInt32(body, ref offset);
        uint versionBack = ReadUInt32(body, ref offset);
        uint packedVersion = ReadUInt32(body, ref offset);
        ushort serverGroup = ReadUInt16(body, ref offset);
        return new LoginRequest(mid, signature, webSite, versionFront, versionBack, packedVersion, serverGroup);
    }

    private static byte[] ReadBlob(byte[] body, ref int offset, string name, int minLength = 0, int maxLength = int.MaxValue)
    {
        uint len = ReadUInt32(body, ref offset);
        if (len < minLength || len > maxLength || offset + len > body.Length)
            throw new InvalidDataException($"Invalid LOGIN {name} length {len}.");
        byte[] value = body.AsSpan(offset, (int)len).ToArray();
        offset += (int)len;
        return value;
    }

    private static string ReadBlobAscii(byte[] body, ref int offset, string name, int minLength, int maxLength)
        => Encoding.ASCII.GetString(ReadBlob(body, ref offset, name, minLength, maxLength));

    private static byte ReadByte(byte[] body, ref int offset)
    {
        if (offset >= body.Length)
            throw new InvalidDataException("LOGIN body truncated.");
        return body[offset++];
    }

    private static ushort ReadUInt16(byte[] body, ref int offset)
    {
        if (offset + 2 > body.Length)
            throw new InvalidDataException("LOGIN body truncated.");
        ushort value = BitConverter.ToUInt16(body, offset);
        offset += 2;
        return value;
    }

    private static uint ReadUInt32(byte[] body, ref int offset)
    {
        if (offset + 4 > body.Length)
            throw new InvalidDataException("LOGIN body truncated.");
        uint value = BitConverter.ToUInt32(body, offset);
        offset += 4;
        return value;
    }
}
