using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace FreshRoot;

// Frame codec, written from the protocol facts in M1-ITEM1-FACTS.md.
// C2S: 13-byte header. S2C: 16-byte header.
// [0]=class, [1:3]=opcode LE, [3:7]=total length LE, [7:11]=checksum,
// [11:13]=sequence, S2C adds 3 zero bytes + [15]=compressed flag.
// Checksum: init 0xFFFFFFFF, table built from constant 0x4DB89129 with the
// reference's table construction, final bitwise NOT, covering bytes from
// offset 11 to the end of the frame. Verified: this construction does NOT
// equal standard CRC-32 (test vector "123456789" gives 0xDEEFC3E9 here,
// 0xCBF43926 for standard CRC-32), so the standard table must NOT be used.
public static class Wire
{
    public const int MaxFrame = 1048576;
    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        uint num = 1;
        for (int step = 128; step != 0; step >>= 1)
        {
            num = (num & 1) != 0 ? (0x4DB89129u ^ (num >> 1)) : (num >> 1);
            for (int i = 0; i < 256; i += step << 1)
                for (int j = 0; j < step; j++)
                    table[i + step + j] = table[i + j] ^ num;
        }
        return table;
    }

    public static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint acc = 0xFFFFFFFFu;
        foreach (var b in data)
            acc = Table[(acc ^ b) & 0xFF] ^ (acc >> 8);
        return ~acc;
    }

    // Encode an S2C frame (16-byte header). compressed=true only for class 0.
    public static byte[] EncodeServer(byte cls, ushort opcode, ushort seq, byte[] body, bool compressed = false)
    {
        if (body.Length > MaxFrame - 16) throw new InvalidDataException("packet bounds");
        var frame = new byte[16 + body.Length];
        frame[0] = cls;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(1), opcode);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(3), frame.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(11), seq);
        body.CopyTo(frame, 16);
        if (cls == 0 && opcode == 1) ObfuscateChannelInfo(frame.AsSpan(16));
        if (compressed)
        {
            if (cls != 0) throw new InvalidDataException("compressed notifications require class 0");
            Array.Clear(frame, 11, 5);
            frame[15] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(7), 1);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(7), Checksum(frame.AsSpan(11)));
        }
        return frame;
    }

    // Decode a C2S frame (13-byte header). Returns (class, opcode, seq, body).
    public static (byte Cls, ushort Op, ushort Seq, byte[] Body) DecodeClient(byte[] frame)
    {
        if (frame.Length < 13 || frame.Length > MaxFrame) throw new InvalidDataException("invalid packet size");
        if (BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(3)) != frame.Length) throw new InvalidDataException("invalid packet size");
        if (Checksum(frame.AsSpan(11)) != BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(7)))
            throw new InvalidDataException("invalid packet checksum");
        var body = frame[13..];
        var op = BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1));
        if (frame[0] == 0 && op == 1) DeobfuscateChannelInfo(body);
        return (frame[0], op, BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(11)), body);
    }

    public static async Task<byte[]> ReadClientFrameAsync(Stream stream, CancellationToken ct)
    {
        var head = new byte[13];
        await stream.ReadExactlyAsync(head, ct);
        int total = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(3));
        if (total < 13 || total > MaxFrame) throw new InvalidDataException("invalid incoming packet size");
        var frame = new byte[total];
        head.CopyTo(frame, 0);
        if (total > 13) await stream.ReadExactlyAsync(frame.AsMemory(13), ct);
        return frame;
    }

    public static async Task<byte[]> ReadServerFrameAsync(Stream stream, CancellationToken ct)
    {
        var head = new byte[16];
        await stream.ReadExactlyAsync(head, ct);
        int total = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(3));
        if (total < 16 || total > MaxFrame) throw new InvalidDataException("invalid incoming packet size");
        var frame = new byte[total];
        head.CopyTo(frame, 0);
        if (total > 16) await stream.ReadExactlyAsync(frame.AsMemory(16), ct);
        return frame;
    }

    // CHANNELINFO body obfuscation: byte ^= 0xB5, then rotate-left 2. Inverse below.
    public static void ObfuscateChannelInfo(Span<byte> body)
    {
        for (int i = 0; i < body.Length; i++)
        {
            int mixed = body[i] ^ 0xB5;
            body[i] = (byte)((mixed << 2) | (mixed >> 6));
        }
    }

    public static void DeobfuscateChannelInfo(Span<byte> body)
    {
        for (int i = 0; i < body.Length; i++)
        {
            int v = body[i];
            body[i] = (byte)(((v << 6) | (v >> 2)) ^ 0xB5);
        }
    }

    // ---- small field helpers (our own layout; documented in Packets.cs) ----
    public static void PutU16(List<byte> w, ushort v) => w.AddRange(BinaryPrimitivesToBytesU16(v));
    public static void PutU32(List<byte> w, uint v) => w.AddRange(BinaryPrimitivesToBytesU32(v));
    public static void PutI32(List<byte> w, int v) => PutU32(w, unchecked((uint)v));
    public static void PutStr(List<byte> w, string s)
    {
        var b = Encoding.UTF8.GetBytes(s ?? "");
        PutU16(w, (ushort)b.Length);
        w.AddRange(b);
    }
    public static void PutFixed(List<byte> w, string s, int size, Encoding? enc = null)
    {
        enc ??= Encoding.ASCII;
        var b = enc.GetBytes(s ?? "");
        int n = Math.Min(b.Length, size);
        w.AddRange(b.AsSpan(0, n).ToArray());
        for (int i = n; i < size; i++) w.Add(0);
    }
    private static byte[] BinaryPrimitivesToBytesU16(ushort v) { var b = new byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, v); return b; }
    private static byte[] BinaryPrimitivesToBytesU32(uint v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); return b; }

    public static ushort ReadU16(byte[] b, ref int off) { var v = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(off)); off += 2; return v; }
    public static uint ReadU32(byte[] b, ref int off) { var v = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(off)); off += 4; return v; }
    public static int ReadI32(byte[] b, ref int off) => unchecked((int)ReadU32(b, ref off));
    public static string ReadStr(byte[] b, ref int off)
    {
        int len = ReadU16(b, ref off);
        if (off + len > b.Length) throw new InvalidDataException("string overruns body");
        var s = Encoding.UTF8.GetString(b, off, len);
        off += len;
        return s;
    }

    // zlib helpers for the 7001 protected replies.
    public static byte[] ZlibCompress(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var zs = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true)) zs.Write(data);
        return ms.ToArray();
    }
    public static byte[] ZlibDecompress(byte[] data)
    {
        using var input = new MemoryStream(data);
        using var zs = new ZLibStream(input, CompressionMode.Decompress);
        using var outMs = new MemoryStream();
        zs.CopyTo(outMs);
        return outMs.ToArray();
    }
    public static byte[] AesEcbEncryptZeroPadded(byte[] data, string key)
    {
        using var aes = Aes.Create();
        aes.Key = Encoding.ASCII.GetBytes(key.PadRight(16, '\0')[..16]);
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        var padded = new byte[(data.Length + 15) / 16 * 16];
        data.CopyTo(padded, 0);
        return aes.EncryptEcb(padded, PaddingMode.None);
    }
    public static byte[] AesEcbDecryptZeroPadded(byte[] data, string key)
    {
        using var aes = Aes.Create();
        aes.Key = Encoding.ASCII.GetBytes(key.PadRight(16, '\0')[..16]);
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        return aes.DecryptEcb(data, PaddingMode.None);
    }
}
