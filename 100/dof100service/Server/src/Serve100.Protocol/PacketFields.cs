using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

public ref struct PacketReader(ReadOnlySpan<byte> bytes)
{
    private readonly ReadOnlySpan<byte> _bytes = bytes;
    private int _position;
    public int Remaining => _bytes.Length - _position;
    public ReadOnlySpan<byte> Raw(int length)
    {
        if (length < 0) throw new ProtocolException("Truncated field");
        if (length > Remaining)
        {
            // 原生帧按块补零，传输层会把尾部 0 裁掉；被裁掉的字段本来就是 0。
            // 原生模式下越界部分按 0 补齐，避免每个协议都要单独注册长度探测（否则直接断线）。
            if (!Native.NativeGameCodec.Enabled || length - Remaining > 64) throw new ProtocolException("Truncated field");
            var padded = new byte[length]; _bytes[_position..].CopyTo(padded); _position = _bytes.Length; return padded;
        }
        var value = _bytes.Slice(_position, length); _position += length; return value;
    }
    public byte U8() => Raw(1)[0];
    public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Raw(2));
    public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Raw(4));
    public ulong U64() => BinaryPrimitives.ReadUInt64LittleEndian(Raw(8));
    public int I32() => BinaryPrimitives.ReadInt32LittleEndian(Raw(4));
    public long I64() => BinaryPrimitives.ReadInt64LittleEndian(Raw(8));
    public ReadOnlySpan<byte> Block(int maximum)
    {
        if (Remaining < 4 && !Native.NativeGameCodec.Enabled) throw new ProtocolException("Truncated length prefix");
        if (Remaining < 4)   // 被裁掉的长度前缀：只接受补齐后为 0 的空块
        { if (BinaryPrimitives.ReadUInt32LittleEndian(Raw(4)) != 0) throw new ProtocolException("Invalid block boundary"); return []; }
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(_bytes[_position..]);
        if (maximum < 0 || length > (uint)maximum || length > (uint)(Remaining - 4))
            throw new ProtocolException("Invalid block boundary");
        _position += 4; return Raw((int)length);
    }
    public string Utf8(int maximum)
    {
        try { return new UTF8Encoding(false, true).GetString(Block(maximum)); }
        catch (DecoderFallbackException) { throw new ProtocolException("Invalid UTF8 field"); }
    }
    public void End() { if (Remaining != 0) throw new ProtocolException("Unexpected field tail"); }
}

public sealed class PacketWriter(int maximum = WireRules.MaximumFrameBytes)
{
    private readonly ArrayBufferWriter<byte> _buffer = new();
    public PacketWriter Raw(ReadOnlySpan<byte> bytes)
    {
        if (maximum < 0 || bytes.Length > maximum - _buffer.WrittenCount) throw new ProtocolException("Field writer budget exceeded");
        _buffer.Write(bytes); return this;
    }
    public PacketWriter U8(byte x) { Span<byte> b = stackalloc byte[1]; b[0] = x; return Raw(b); }
    public PacketWriter U16(ushort x) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b,x); return Raw(b); }
    public PacketWriter U32(uint x) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b,x); return Raw(b); }
    public PacketWriter U64(ulong x) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteUInt64LittleEndian(b,x); return Raw(b); }
    public PacketWriter F32(float x)=>U32(BitConverter.SingleToUInt32Bits(x));
    public PacketWriter I32(int x) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(b,x); return Raw(b); }
    public PacketWriter I64(long x) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteInt64LittleEndian(b,x); return Raw(b); }
    public PacketWriter Block(ReadOnlySpan<byte> x)
    {
        if(x.Length>maximum-_buffer.WrittenCount-4)throw new ProtocolException("Block writer budget exceeded");
        U32((uint)x.Length);return Raw(x);
    }
    public byte[] Bytes() => _buffer.WrittenSpan.ToArray();
}
