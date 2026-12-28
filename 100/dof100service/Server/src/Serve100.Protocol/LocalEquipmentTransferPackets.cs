namespace Serve100.Protocol;

public sealed record LocalCarveRequest(byte Mode,ushort Source,uint Equipment,ushort Destination,uint Product,byte KeepLevel,byte KeepForge);
public sealed record LocalConversionRequest(short TicketSlot,uint Ticket,ushort Slot,uint Equipment,byte InstanceFlag);
public sealed record LocalBreathRequest(short MaterialSlot,uint Material,byte List,ushort Slot,uint Equipment,byte Option);
public readonly record struct LocalConversionDebit(ushort Slot,uint Count);

public static class LocalEquipmentTransferPackets
{
    public const ushort Carve=1721,Convert=271,Breath=370;
    // 00CF67F0 与 010814DC 均写 16 字节。升级原地换模，目标槽为 FFFF。
    public static LocalCarveRequest ReadCarve(ReadOnlySpan<byte> body)
    {
        if(body.Length!=16||body[0]>1||body[13]>1||body[14]>1||body[15]!=1)
            throw new ProtocolException("Invalid carving selectors");
        var r=new PacketReader(body);
        var request=new LocalCarveRequest(r.U8(),r.U16(),r.U32(),r.U16(),r.U32(),r.U8(),r.U8());
        _=r.U8();r.End();
        if((request.Mode==1)!=(request.Destination==ushort.MaxValue))throw new ProtocolException("Invalid carving target");
        return request;
    }
    // 03260D78、04AF83AE 写无第二件的 U16 与 U32，值均为 65535。
    public static LocalConversionRequest ReadConversion(ReadOnlySpan<byte> body)
    {
        if(body.Length!=19)throw new ProtocolException("Invalid equipment conversion length");
        var r=new PacketReader(body);
        var request=new LocalConversionRequest(unchecked((short)r.U16()),r.U32(),r.U16(),r.U32(),r.U8());
        if(r.U16()!=ushort.MaxValue||r.U32()!=ushort.MaxValue)throw new ProtocolException("Additional conversion input is unsupported");
        r.End();return request;
    }
    // 04C84DC0 将材料格、编号、装备容器、格、编号与原始技能选项依次写入。
    public static LocalBreathRequest ReadBreath(ReadOnlySpan<byte> body)
    {
        if(body.Length!=14)throw new ProtocolException("Invalid chronicle breath length");
        var r=new PacketReader(body);
        var request=new LocalBreathRequest(unchecked((short)r.U16()),r.U32(),r.U8(),r.U16(),r.U32(),r.U8());
        r.End();return request;
    }
    public static byte[] Carved(byte mode,ushort slot,uint equipment)=>new PacketWriter(8).U8(1).U8(mode).U16(slot).U32(equipment).Bytes();
    public static byte[] Converted(bool success,IReadOnlyList<LocalConversionDebit> payments)
    {
        var w=new PacketWriter().U8(1).U8(success?(byte)1:(byte)0).U8(checked((byte)payments.Count));
        foreach(var debit in payments)w.U8(0).U16(debit.Slot).U32(debit.Count);
        return w.Bytes();
    }
    public static byte[] Refined(ushort source,uint remaining,byte list,ushort target)
        =>new PacketWriter(10).U8(1).U16(source).U16(checked((ushort)remaining)).U8(1).U8(list).U16(target).U8(0).Bytes();
}
