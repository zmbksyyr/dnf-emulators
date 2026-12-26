using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Protocol;

public static class LocalGameOptionPackets
{
    public const ushort SaveOpcode=197, NotificationOpcode=173;
    public const int DataLength=372;
    public static ImmutableArray<byte> ReadSave(ReadOnlySpan<byte> body)
    {
        if(body.Length!=DataLength+4 || BinaryPrimitives.ReadUInt32LittleEndian(body)!=DataLength)
            throw new ProtocolException("Invalid native game option snapshot length");
        return ImmutableArray.CreateRange(body[4..].ToArray());
    }
    // 1 转职/觉醒特效等级，55 通用装扮，74 觉醒装扮。客户端勾选后只存 C197，
    // 外观由服务端下发的标志决定：N343，以及 N2 Mode0 尾部 +94。
    public const ushort DisplayOpcode=343;
    public const byte DefaultDisplayFlags=8;
    public static byte DisplayFlags(ReadOnlySpan<byte> options)
    {
        if(options.Length!=DataLength)return DefaultDisplayFlags;
        int flags=Value(options,1) switch {1=>1<<1,2=>1<<5,3 or 4=>1<<6,_=>0};
        if(Value(options,55)==0)flags|=1<<3;
        if(Value(options,74)==0)flags|=1<<4;
        return (byte)flags;
        static ushort Value(ReadOnlySpan<byte> data,int index)=>BinaryPrimitives.ReadUInt16LittleEndian(data[(index*2)..]);
    }
    public static byte[] Display(ushort actor,byte flags)=>new PacketWriter(3).U16(actor).U8(flags).Bytes();
    // C197 在关闭设置时也可能重发相同内容，只在值改变时向当前连接同步一次 N173。
    public static byte[]? ChangedRestore(ReadOnlySpan<byte> previous,ReadOnlySpan<byte> saved)
        =>previous.SequenceEqual(saved)?null:Restore(saved);
    public static byte[] Restore(ReadOnlySpan<byte> options)
    {
        if(options.Length!=DataLength)throw new ArgumentException("Expected native game option snapshot",nameof(options));
        // Native 173 reads the option block followed by two quick-chat blocks.
        // Their zero lengths leave the client's existing quick-chat buffers intact.
        var body=new byte[4+DataLength+8];
        BinaryPrimitives.WriteUInt32LittleEndian(body,DataLength);options.CopyTo(body.AsSpan(4));
        return body;
    }
}
