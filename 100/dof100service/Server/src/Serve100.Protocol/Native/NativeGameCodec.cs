using System.Buffers.Binary;
using System.IO.Compression;

namespace Serve100.Protocol.Native;

/// <summary>
/// Per-connection bridge between S9A1's plaintext game frames and the unpatched client's native codec
/// (the same scheme the 115CN source implements: 0/1 = zlib + ChannelInfoCipher, every later body is
/// encrypted by <c>opcode % 14</c> with the 334-byte session material carried in 0/1 field 3).
/// S9A1 handlers keep seeing plaintext; only the socket edge changes.
/// </summary>
public sealed class NativeGameCodec : IDisposable
{
    /// <summary>Server:NativeGameCodec. Off keeps S9A1's plaintext wire (for its own patched client).</summary>
    public static bool Enabled { get; set; }

    private Cn115CipherDispatch? _dispatch;

    public bool Ready => _dispatch != null;

    /// <summary>
    /// The client pads every body to the slot's block size and the header only carries the padded
    /// length, while S9A1 parsers check exact lengths. Returns the frame re-cut to each plausible
    /// real length, most likely first: trailing zeros trimmed (never below padded-block+1), then
    /// one byte longer at a time up to the padded length.
    /// </summary>
    public static IEnumerable<byte[]> LengthCandidates(byte[] padded)
    {
        if (padded.Length <= 13) { yield return padded; yield break; }
        ushort op = BinaryPrimitives.ReadUInt16LittleEndian(padded.AsSpan(1));
        int block = Cn115CipherDispatch.Slots[Cn115CipherDispatch.SelectAlgo(op)].BlockSize;
        int full = padded.Length - 13;
        int minimum = Math.Max(1, full - block + 1);
        int last = padded.AsSpan(13).LastIndexOfAnyExcept((byte)0) + 1;
        for (int length = Math.Max(minimum, last); length <= full; length++)
        {
            byte[] cut = padded[..(13 + length)];
            BinaryPrimitives.WriteInt32LittleEndian(cut.AsSpan(3), cut.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(cut.AsSpan(7), PacketCodec.Checksum(cut.AsSpan(11)));
            yield return cut;
        }
    }

    /// <summary>S9A1 S&gt;C frame (16-byte header, plaintext body) to native wire bytes.</summary>
    public byte[] Outbound(byte[] raw)
    {
        if (raw.Length < 16) return raw;
        byte @class = raw[0];
        ushort op = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(1));
        bool compressed = raw[15] == 1;
        var body = raw.AsSpan(16);
        if (@class == 0 && op == LocalChannelInformationPackets.Opcode && _dispatch == null)
        {
            byte[] material = ReadMaterial(body);
            _dispatch = new Cn115CipherDispatch(material);
            return Seal(0, op, ChannelInfoCipher.Encrypt(Zlib(body)), compressed: true);
        }
        if (_dispatch == null) return raw;
        byte[] encrypted = _dispatch.Encrypt(op, body);
        // 对照原版（成品服抓包 684/684 帧验证）：头 [7] = CRC(密文)，[11] = CRC(补齐后的明文)。
        // 两处都写密文 CRC 时，客户端报 "Different from server's NOTI packet count"，进不了游戏。
        byte[] padded = new byte[encrypted.Length];
        body.Slice(0, Math.Min(body.Length, padded.Length)).CopyTo(padded);
        return Seal(@class, op, encrypted, compressed, PacketCodec.Checksum(padded));
    }

    /// <summary>Native C&gt;S frame (13-byte header, encrypted body) to an S9A1 plaintext frame.</summary>
    public byte[] Inbound(byte[] raw)
    {
        if (_dispatch == null || raw.Length <= 13) return raw;
        ushort op = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(1));
        int block = Cn115CipherDispatch.Slots[Cn115CipherDispatch.SelectAlgo(op)].BlockSize;
        if ((raw.Length - 13) % block != 0) return raw;
        byte[] plain = _dispatch.Decrypt(op, raw.AsSpan(13));
        byte[] result = (byte[])raw.Clone();
        plain.CopyTo(result, 13);
        // The client checksums seq+plaintext, which is exactly what S9A1 verifies; refresh it
        // anyway so a padding-only difference cannot drop the connection during bring-up.
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(7), PacketCodec.Checksum(result.AsSpan(11)));
        return result;
    }

    public static byte[] Seal(byte @class, ushort op, ReadOnlySpan<byte> encrypted, bool compressed, uint? plainCrc = null)
    {
        byte[] raw = new byte[16 + encrypted.Length];
        raw[0] = @class;
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(1), op);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(3), raw.Length);
        uint crc = PacketCodec.Checksum(encrypted);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(7), crc);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(11), plainCrc ?? crc);
        raw[15] = compressed ? (byte)1 : (byte)0;
        encrypted.CopyTo(raw.AsSpan(16));
        return raw;
    }

    private static byte[] Zlib(ReadOnlySpan<byte> data)
    {
        using var stream = new MemoryStream();
        using (var z = new ZLibStream(stream, CompressionLevel.Optimal, leaveOpen: true)) z.Write(data);
        return stream.ToArray();
    }

    /// <summary>0/1 body = u32 length + protobuf; field 3 holds the 334-byte material.</summary>
    private static byte[] ReadMaterial(ReadOnlySpan<byte> body)
    {
        int i = 4;
        while (i < body.Length)
        {
            ulong key = Varint(body, ref i);
            switch (key & 7)
            {
                case 0: Varint(body, ref i); break;
                case 2:
                    int length = checked((int)Varint(body, ref i));
                    if (key >> 3 == 3 && length == LocalChannelInformationPackets.CodecMaterialLength)
                        return body.Slice(i, length).ToArray();
                    i += length; break;
                default: throw new ProtocolException("Unsupported wire type in 0/1");
            }
        }
        throw new ProtocolException("0/1 carries no codec material");
    }

    private static ulong Varint(ReadOnlySpan<byte> data, ref int i)
    {
        ulong value = 0;
        for (int shift = 0; shift < 64; shift += 7)
        {
            byte b = data[i++];
            value |= (ulong)(b & 127) << shift;
            if (b < 128) return value;
        }
        throw new ProtocolException("Varint overflow");
    }

    public void Dispose() => _dispatch?.Dispose();
}
