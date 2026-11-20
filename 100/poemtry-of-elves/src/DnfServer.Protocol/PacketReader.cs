// Little-endian packet body reader, the mirror of PacketWriter.

using System.Text;

namespace DnfServer.Protocol;

public sealed class PacketReader
{
    private readonly byte[] _buf;
    private int _pos;

    public PacketReader(byte[] body)
    {
        _buf = body;
        _pos = 0;
    }

    public int Remaining => _buf.Length - _pos;

    public byte U8() => _buf[_pos++];

    public ushort U16()
    {
        ushort v = (ushort)(_buf[_pos] | (_buf[_pos + 1] << 8));
        _pos += 2;
        return v;
    }

    public short I16() => (short)U16();

    public uint U32()
    {
        uint v = (uint)(_buf[_pos] | (_buf[_pos + 1] << 8) | (_buf[_pos + 2] << 16) | (_buf[_pos + 3] << 24));
        _pos += 4;
        return v;
    }

    public int I32() => (int)U32();

    public ulong U64()
    {
        ulong v = 0;
        for (int i = 0; i < 8; i++)
            v |= (ulong)_buf[_pos + i] << (8 * i);
        _pos += 8;
        return v;
    }

    public byte[] Bytes(int count)
    {
        byte[] v = _buf.AsSpan(_pos, count).ToArray();
        _pos += count;
        return v;
    }

    public void Skip(int count) => _pos += count;

    // Length-prefixed string, raw bytes.
    public byte[] Dstr()
    {
        uint len = U32();
        return Bytes((int)len);
    }

    public string Dstr(Encoding encoding)
        => encoding.GetString(Dstr());
}
