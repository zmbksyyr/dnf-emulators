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
    public static bool JobEffectEnabled(ReadOnlySpan<byte> options)
        =>options.Length==DataLength&&BinaryPrimitives.ReadUInt16LittleEndian(options[2..]) is >=1 and <=4;
    public static bool IsJobEffectReset(ReadOnlySpan<byte> saved,ReadOnlySpan<byte> incoming)
        =>JobEffectEnabled(saved)&&incoming.Length==DataLength&&BinaryPrimitives.ReadUInt16LittleEndian(incoming[2..])==0
            &&saved[..2].SequenceEqual(incoming[..2])&&saved[4..].SequenceEqual(incoming[4..]);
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
    public const ushort PhraseOpcode=368, SwitchOpcode=1932;
    // 两页快捷聊天，每页 5 条、每条 60 字节，以 0 结尾。
    public const int PhraseLength=60, PhrasePageLength=5*PhraseLength;

    /// <summary>C368：U8 页号、U32 长度、一页快捷聊天。结束符之后的旧内容清零。</summary>
    public static (int Page,byte[] Data) ReadPhrases(ReadOnlySpan<byte> body)
    {
        if(body.Length!=5+PhrasePageLength||body[0]>1||BinaryPrimitives.ReadUInt32LittleEndian(body[1..])!=PhrasePageLength)
            throw new ProtocolException("Invalid quick chat page");
        var page=new byte[PhrasePageLength];
        for(int at=0;at<PhrasePageLength;at+=PhraseLength)
        {
            var line=body.Slice(5+at,PhraseLength);
            int end=line.IndexOf((byte)0);
            if(end<0)throw new ProtocolException("Quick chat line is not terminated");
            line[..end].CopyTo(page.AsSpan(at));
        }
        return (Page:body[0],page);
    }

    /// <summary>C1932：开关编号和值。低 16 位是值，高 16 位标记已设置。</summary>
    public static uint WithSwitch(uint flags,ReadOnlySpan<byte> body)
    {
        if(body.Length!=2||body[0]>1||body[1]>1)throw new ProtocolException("Invalid game option switch");
        uint bit=1u<<body[0];
        return flags&~bit|bit<<16|(body[1]==1?bit:0u);
    }

    /// <summary>N173 末尾是两页快捷聊天和 U32 开关。</summary>
    public static byte[] Restore(ReadOnlySpan<byte> options,ReadOnlySpan<byte> first,ReadOnlySpan<byte> second,uint flags)
    {
        var head=Restore(options);
        var writer=new PacketWriter().Raw(head[..^8]);
        writer.U32((uint)first.Length).Raw(first.ToArray()).U32((uint)second.Length).Raw(second.ToArray());
        return writer.U32(flags).Bytes();
    }
    public static byte[] Restore(ReadOnlySpan<byte> options)
    {
        if(options.Length is not (0 or DataLength))throw new ArgumentException("Expected native game option snapshot",nameof(options));
        // N173 依次读取账号设置和两页快捷聊天。账号首次登录用空块触发客户端创建默认值，
        // 不发该通知会让 UI 大小（索引 90）一直走未初始化分支。
        var body=new byte[4+options.Length+8];
        BinaryPrimitives.WriteUInt32LittleEndian(body,(uint)options.Length);options.CopyTo(body.AsSpan(4));
        return body;
    }
}
