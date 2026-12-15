using System.Buffers.Binary;

namespace Serve100.Protocol.Native;

/// <summary>仅处理原生登录 N108 的已补齐模板。保留其余活动及附加项的原始字节和顺序。</summary>
public static class NativeEventListTemplate
{
    public static byte[] WithoutEvent(ReadOnlySpan<byte> template,ushort excluded)
    {
        var reader=new PacketReader(template);
        int count=reader.U16();
        var result=new byte[template.Length];
        int cursor=sizeof(ushort);
        ushort kept=0;
        for(int i=0;i<count;i++)
        {
            int start=template.Length-reader.Remaining;
            ushort id=reader.U16();
            SkipFields(ref reader);
            if(id==excluded)continue;
            var row=template[start..^reader.Remaining];
            row.CopyTo(result.AsSpan(cursor));
            cursor+=row.Length;
            kept++;
        }
        BinaryPrimitives.WriteUInt16LittleEndian(result,kept);

        // 附加项在全部变长活动行之后，独立计数；每项为 U16 活动号 + 12 个 U32。
        int extras=reader.U8(),extraCountAt=cursor++;
        for(int i=0;i<extras;i++)
        {
            var extra=reader.Raw(sizeof(ushort)+12*sizeof(uint));
            if(BinaryPrimitives.ReadUInt16LittleEndian(extra)==excluded)continue;
            extra.CopyTo(result.AsSpan(cursor));
            cursor+=extra.Length;
            result[extraCountAt]++;
        }
        int block=Cn115CipherDispatch.Slots[Cn115CipherDispatch.SelectAlgo(108)].BlockSize;
        if(template.Length%block!=0||reader.Remaining>=block||reader.Raw(reader.Remaining).IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid N108 template padding");
        return result[..(cursor+(block-cursor%block)%block)];
    }

    private static void SkipFields(ref PacketReader reader)
    {
        reader.U32();
        reader.Block(reader.Remaining);
        reader.Block(reader.Remaining);
        byte detail=reader.U8();
        if(detail==0)return;
        if(detail!=1)throw new ProtocolException("Unknown N108 template detail flag");
        // 模板详情：两个原样保留的字节、三个 DSTR、起止时间、两个 DSTR 和一个尾字节。
        reader.Raw(2);
        for(int i=0;i<3;i++)reader.Block(reader.Remaining);
        reader.U32();
        reader.U32();
        reader.Block(reader.Remaining);
        reader.Block(reader.Remaining);
        reader.U8();
    }
}
