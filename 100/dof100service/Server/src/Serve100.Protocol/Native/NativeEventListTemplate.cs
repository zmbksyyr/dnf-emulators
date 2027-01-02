using System.Buffers.Binary;

namespace Serve100.Protocol.Native;

/// <summary>仅处理原生登录 N108 的已补齐模板。保留其余活动及附加项的原始字节和顺序。</summary>
public static class NativeEventListTemplate
{
    public static byte[] WithoutEvent(ReadOnlySpan<byte> template,ushort excluded,(uint Start,uint End)? battlePass=null)
    {
        // Zero dates hide both the activity and its independent extra. A null override preserves the template.
        if(battlePass is {} dates && dates!=(0u,0u) && (dates.Start==0||dates.Start>=dates.End||dates.End>int.MaxValue))
            throw new ProtocolException("Invalid N108 Battle Pass schedule");
        bool Remove(ushort id)=>id==excluded||id==2520&&battlePass==(0u,0u);
        var reader=new PacketReader(template);
        int count=reader.U16();
        var result=new byte[template.Length];
        int cursor=sizeof(ushort);
        ushort kept=0;
        for(int i=0;i<count;i++)
        {
            int start=template.Length-reader.Remaining;
            ushort id=reader.U16();
            int datesAt=SkipFields(ref reader);
            if(Remove(id))continue;
            var row=template[start..^reader.Remaining];
            row.CopyTo(result.AsSpan(cursor));
            if(id==2520&&battlePass is {} active&&datesAt>=0)
            {
                int offset=cursor+template.Length-datesAt-start;
                BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset),active.Start);
                BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset+4),active.End);
            }
            cursor+=row.Length;
            kept++;
        }
        BinaryPrimitives.WriteUInt16LittleEndian(result,kept);

        // 附加项在全部变长活动行之后，独立计数；每项为 U16 活动号 + 12 个 U32。
        int extras=reader.U8(),extraCountAt=cursor++;
        for(int i=0;i<extras;i++)
        {
            var extra=reader.Raw(sizeof(ushort)+12*sizeof(uint));
            ushort id=BinaryPrimitives.ReadUInt16LittleEndian(extra);
            if(Remove(id))continue;
            extra.CopyTo(result.AsSpan(cursor));
            if(id==2520&&battlePass is {} active)
                BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(cursor+2),active.End);
            cursor+=extra.Length;
            result[extraCountAt]++;
        }
        int block=Cn115CipherDispatch.Slots[Cn115CipherDispatch.SelectAlgo(108)].BlockSize;
        if(template.Length%block!=0||reader.Remaining>=block||reader.Raw(reader.Remaining).IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid N108 template padding");
        return result[..(cursor+(block-cursor%block)%block)];
    }

    /// <summary>在活动行最前面加一个没有详情的活动。客户端按活动号建表，行的先后不影响判断。</summary>
    public static byte[] WithEvent(ReadOnlySpan<byte> list,ushort id)
    {
        var reader=new PacketReader(list);
        int count=reader.U16();
        for(int i=0;i<count;i++){reader.U16();SkipFields(ref reader);}
        reader.Raw(reader.U8()*(sizeof(ushort)+12*sizeof(uint)));
        int end=list.Length-reader.Remaining,block=Cn115CipherDispatch.Slots[Cn115CipherDispatch.SelectAlgo(108)].BlockSize;
        var w=new PacketWriter().U16(checked((ushort)(count+1))).U16(id).U32(0).Block([]).Block([]).U8(0).Raw(list[2..end]);
        int length=end+15;
        return w.Raw(new byte[(block-length%block)%block]).Bytes();
    }

    public sealed record Activity(ushort Id,string? Name,string Description,string Image,uint Start,uint End);

    public sealed record CalendarEdit(ushort Id,bool Open,bool? Detail,string? Title,string DefaultTitle,uint? Start,uint? End,string? Description=null);

    // 不能用合成活动行替换登录模板。旧行中有本版专用的图文、日期和非显示字段。
    public static byte[] UpdateCalendar(ReadOnlySpan<byte> source,IReadOnlyDictionary<ushort,CalendarEdit> settings,long now)
    {
        var r=new PacketReader(source);
        var writer=new PacketWriter();
        int count=r.U16();
        int kept=0;
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var encoding=System.Text.Encoding.GetEncoding(54936);
        for(int i=0;i<count;i++)
        {
            int start=source.Length-r.Remaining;
            ushort id=r.U16();
            if(!settings.TryGetValue(id,out var row)||!row.Open)
            {
                SkipFields(ref r);
                if(row==null){writer.Raw(source[start..^r.Remaining]);kept++;}
                continue;
            }
            kept++;
            uint category=r.U32();
            var a=r.Block(r.Remaining);
            var b=r.Block(r.Remaining);
            bool detail=r.U8()!=0;
            bool show=row.Detail??detail;
            writer.U16(id).U32(show&&!detail?1u:!show?0u:category).Block(a).Block(b).U8(show?(byte)1:(byte)0);
            byte type=2,tag=4,icon=0;
            ReadOnlySpan<byte> name=[],title=[],label=[],image=[],description=[];
            uint from=1577808000u,until=int.MaxValue;
            if(detail)
            {
                type=r.U8();tag=r.U8();
                name=r.Block(r.Remaining);title=r.Block(r.Remaining);label=r.Block(r.Remaining);
                from=r.U32();until=r.U32();
                image=r.Block(r.Remaining);description=r.Block(r.Remaining);icon=r.U8();
            }
            if(!show)continue;
            // 日历自动加载首项。采矿的 AioliteMining/0/0 会打开完整窗口，移到「特殊」组，保留点击入口。
            if(id==4170&&tag==1)tag=3;
            if(row.Title!=null||!detail)name=title=encoding.GetBytes(row.Title??row.DefaultTitle);
            if(row.Description!=null)description=encoding.GetBytes(row.Description);
            if(row.Start is {} begin&&row.End is {} end)
            {
                from=id==2520?Math.Max(from,begin):begin;
                until=id==2520?Math.Min(until,end):end;
            }
            else if(id!=2520&&(until<=now||from>now)){from=1577808000u;until=int.MaxValue;}
            writer.U8(type).U8(tag).Block(name).Block(title).Block(label).U32(from).U32(until).Block(image).Block(description).U8(icon);
        }
        var output=new PacketWriter().U16(checked((ushort)kept)).Raw(writer.Bytes());
        int extras=r.U8(),sent=0;
        var tail=new PacketWriter();
        for(int i=0;i<extras;i++)
        {
            ushort id=r.U16();
            uint value=r.U32();
            var rest=r.Raw(44);
            if(settings.TryGetValue(id,out var row))
            {
                if(!row.Open)continue;
                if(id==2520&&row.End is {} end)value=Math.Min(value,end);
            }
            tail.U16(id).U32(value).Raw(rest);
            sent++;
        }
        return output.U8((byte)sent).Raw(tail.Bytes()).Bytes();
    }

    // RVA 037BCE50 先读所有活动，再由 037BBD60 读取扩展项。不要覆盖原有 2363、2520。
    public static byte[] WithActivities(ReadOnlySpan<byte> list,IReadOnlyList<Activity> rows)
    {
        var reader=new PacketReader(list);
        int count=reader.U16();
        HashSet<ushort> seen=[];
        for(int i=0;i<count;i++){seen.Add(reader.U16());SkipFields(ref reader);}
        int split=list.Length-reader.Remaining;
        int extras=reader.U8();
        var tail=reader.Raw(extras*50);
        bool battle=false,privilege=false;
        var w=new PacketWriter().U16(checked((ushort)(count+rows.Count))).Raw(list[2..split]);
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var encoding=System.Text.Encoding.GetEncoding(54936);
        foreach(var row in rows)
        {
            if(!seen.Add(row.Id))throw new ProtocolException("Duplicate N108 activity");
            battle|=row.Id==2532;
            privilege|=row.Id==2484;
            bool detail=row.Name!=null;
            w.U16(row.Id).U32(detail?1u:0u).Block([]).Block([]).U8(detail?(byte)1:(byte)0);
            if(!detail)continue;
            var title=encoding.GetBytes(row.Name!);
            w.U8(2).U8(4).Block(title).Block(title).Block([]).U32(row.Start).U32(row.End)
                .Block(encoding.GetBytes(row.Image)).Block(encoding.GetBytes(row.Description)).U8(row.Image.Length==0?(byte)0:(byte)1);
        }
        bool flower=rows.Any(r=>r.Id==2370);
        w.U8(checked((byte)(extras+(battle?1:0)+(privilege?1:0)+(flower?1:0)))).Raw(tail);
        if(flower)w.U16(2370).U32(2).U32(8).U32(16).U32(24).U32(32).Raw(new byte[28]);
        // 037D9DDF / 0141EA10 保存第一项，00F76ADB 先读该值再判定租赁资格。
        if(privilege)w.U16(2484).U32(1).Raw(new byte[44]);
        if(battle)w.U16(2532).U32(0).U32(50).U32(1800).Raw(new byte[36]);
        var bytes=w.Bytes();
        int block=Cn115CipherDispatch.Slots[Cn115CipherDispatch.SelectAlgo(108)].BlockSize;
        Array.Resize(ref bytes,bytes.Length+(block-bytes.Length%block)%block);
        return bytes;
    }

    private static int SkipFields(ref PacketReader reader)
    {
        reader.U32();
        reader.Block(reader.Remaining);
        reader.Block(reader.Remaining);
        byte detail=reader.U8();
        if(detail==0)return -1;
        if(detail!=1)throw new ProtocolException("Unknown N108 template detail flag");
        // 模板详情：两个原样保留的字节、三个 DSTR、起止时间、两个 DSTR 和一个尾字节。
        reader.Raw(2);
        for(int i=0;i<3;i++)reader.Block(reader.Remaining);
        int datePosition=reader.Remaining;
        reader.U32();
        reader.U32();
        reader.Block(reader.Remaining);
        reader.Block(reader.Remaining);
        reader.U8();
        return datePosition;
    }
}
