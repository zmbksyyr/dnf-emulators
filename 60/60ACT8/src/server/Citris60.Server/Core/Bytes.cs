using System.Buffers.Binary;
using System.Text;

namespace Citris60.Server;

/// <summary>
/// 小端字节序读写与动态二进制缓冲区（对应 C++ core/bytes.h）。
/// </summary>
public static class BinaryHelpers
{
    public static ushort RdU16(ReadOnlySpan<byte> p) => BinaryPrimitives.ReadUInt16LittleEndian(p);
    public static short RdI16(ReadOnlySpan<byte> p) => BinaryPrimitives.ReadInt16LittleEndian(p);
    public static uint RdU32(ReadOnlySpan<byte> p) => BinaryPrimitives.ReadUInt32LittleEndian(p);
    public static int RdI32(ReadOnlySpan<byte> p) => BinaryPrimitives.ReadInt32LittleEndian(p);
    public static ulong RdU64(ReadOnlySpan<byte> p) => BinaryPrimitives.ReadUInt64LittleEndian(p);
    public static long RdI64(ReadOnlySpan<byte> p) => BinaryPrimitives.ReadInt64LittleEndian(p);

    public static ushort RdU16(byte[] buf, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(offset, 2));
    public static uint RdU32(byte[] buf, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(offset, 4));
    public static ulong RdU64(byte[] buf, int offset) => BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(offset, 8));

    public static void WrU16(Span<byte> p, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(p, v);
    public static void WrU32(Span<byte> p, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(p, v);
    public static void WrU64(Span<byte> p, ulong v) => BinaryPrimitives.WriteUInt64LittleEndian(p, v);

    public static void WrU16(byte[] buf, int offset, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(offset, 2), v);
    public static void WrU32(byte[] buf, int offset, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(offset, 4), v);
    public static void WrU64(byte[] buf, int offset, ulong v) => BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(offset, 8), v);

    public static string HexPrefix(ReadOnlySpan<byte> bytes, int limit = 32)
    {
        int n = Math.Min(bytes.Length, limit);
        if (n == 0) return string.Empty;
        var sb = new StringBuilder(n * 3 + 4);
        for (int i = 0; i < n; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(bytes[i].ToString("X2"));
        }
        if (bytes.Length > limit) sb.Append(" ...");
        return sb.ToString();
    }
}

public sealed class ByteBuffer
{
    private readonly List<byte> _buf;

    public ByteBuffer() => _buf = new List<byte>();
    public ByteBuffer(int capacity) => _buf = new List<byte>(capacity);

    public int Size => _buf.Count;
    public List<byte> RawList => _buf;
    public byte[] Raw() => _buf.ToArray();
    public byte[] ToArray() => _buf.ToArray();

    public void Reserve(int n) => _buf.EnsureCapacity(n);
    public void Clear() => _buf.Clear();

    public void U8(byte v) => _buf.Add(v);
    public void U16(ushort v)
    {
        _buf.Add((byte)(v & 0xFF));
        _buf.Add((byte)(v >> 8));
    }
    public void U32(uint v)
    {
        _buf.Add((byte)(v & 0xFF));
        _buf.Add((byte)((v >> 8) & 0xFF));
        _buf.Add((byte)((v >> 16) & 0xFF));
        _buf.Add((byte)((v >> 24) & 0xFF));
    }
    public void U64(ulong v)
    {
        U32((uint)(v & 0xFFFFFFFFu));
        U32((uint)(v >> 32));
    }

    public void I8(sbyte v) => U8(unchecked((byte)v));
    public void I16(short v) => U16(unchecked((ushort)v));
    public void I32(int v) => U32(unchecked((uint)v));
    public void I64(long v) => U64(unchecked((ulong)v));

    public void Append(ReadOnlySpan<byte> data)
    {
        for (int i = 0; i < data.Length; i++)
            _buf.Add(data[i]);
    }

    public void Append(byte[] data) => _buf.AddRange(data);
    public void Append(byte[] data, int offset, int length) => Append(data.AsSpan(offset, length));

    public void AppendZeros(int count)
    {
        for (int i = 0; i < count; i++)
            _buf.Add(0);
    }

    public void AsciiFixed(string text, int width)
    {
        if (width <= 0) return;
        byte[] ascii = Encoding.ASCII.GetBytes(text ?? string.Empty);
        int n = Math.Min(ascii.Length, width - 1);
        for (int i = 0; i < n; i++)
            _buf.Add(ascii[i]);
        for (int i = n; i < width; i++)
            _buf.Add(0);
    }

    public void WireString(ReadOnlySpan<byte> rawBytes)
    {
        U32((uint)rawBytes.Length);
        Append(rawBytes);
    }

    public void ClientString(string text, int maxByteLimit = 256)
    {
        if (string.IsNullOrEmpty(text))
        {
            U32(0);
            return;
        }
        if (ClientText.EncodeClientText(text, maxByteLimit, out byte[] encoded))
        {
            WireString(encoded);
        }
        else
        {
            byte[] fallback = Encoding.UTF8.GetBytes(text);
            WireString(fallback);
        }
    }
}
