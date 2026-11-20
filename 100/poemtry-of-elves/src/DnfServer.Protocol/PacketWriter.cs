// Little-endian packet body writer. The DNF client reads every multi-byte
// field little-endian. Dstr = u32 length + raw bytes (no terminator).

using System.Text;

namespace DnfServer.Protocol;

public sealed class PacketWriter
{
    private readonly List<byte> _buf = new();

    public int Length => _buf.Count;

    public void U8(byte value) => _buf.Add(value);

    public void U16(ushort value)
    {
        _buf.Add((byte)(value & 0xFF));
        _buf.Add((byte)((value >> 8) & 0xFF));
    }

    public void I16(short value) => U16((ushort)value);

    public void U32(uint value)
    {
        _buf.Add((byte)(value & 0xFF));
        _buf.Add((byte)((value >> 8) & 0xFF));
        _buf.Add((byte)((value >> 16) & 0xFF));
        _buf.Add((byte)((value >> 24) & 0xFF));
    }

    public void I32(int value) => U32((uint)value);

    public void U64(ulong value)
    {
        for (int i = 0; i < 8; i++)
            _buf.Add((byte)((value >> (8 * i)) & 0xFF));
    }

    public void Bytes(ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
            _buf.Add(b);
    }

    public void Zeros(int count)
    {
        for (int i = 0; i < count; i++)
            _buf.Add(0);
    }

    // Length-prefixed string, raw bytes, no terminator.
    public void Dstr(byte[] data)
    {
        U32((uint)data.Length);
        Bytes(data);
    }

    public void Dstr(string text, Encoding encoding)
        => Dstr(encoding.GetBytes(text));

    public byte[] ToArray() => _buf.ToArray();
}
