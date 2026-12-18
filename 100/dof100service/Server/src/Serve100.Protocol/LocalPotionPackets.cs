namespace Serve100.Protocol;

public sealed record LocalPotionUseRequest(ushort Slot,byte List,uint NativeReference,uint TemplateId,uint Reserved);
public static class LocalPotionPackets
{
    public static LocalPotionUseRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (15 or 16))throw new ProtocolException("Potion request length is invalid");
        var reader=new PacketReader(body);
        var value=new LocalPotionUseRequest(reader.U16(),reader.U8(),reader.U32(),reader.U32(),reader.U32());
        // 100 客户端在保留字段后多写 1 个零字节（共 16 字节）。
        if(reader.Remaining==1&&reader.U8()!=0)throw new ProtocolException("Potion request trailing byte must be zero");
        reader.End();
        // Failure also queries the native inventory by list. Never echo an unknown list.
        if(value.List is not (0 or 7)||value.List==7&&value.Slot is <216 or >271
            ||value.NativeReference==0||value.TemplateId is 0 or >int.MaxValue||value.Reserved!=0)
            throw new ProtocolException("Potion request has an unsupported inventory, native reference, template or reserved tail");
        return value;
    }
    // 回包 16 字节：结果 + 栏位 + 列表 + 引用 + 模板 + 4 字节零。
    public static byte[] Accepted(LocalPotionUseRequest use)=>new PacketWriter(16).U8(1).U16(use.Slot).U8(use.List)
        .U32(use.NativeReference).U32(use.TemplateId).U32(0).Bytes();
    // ACK44 failure has no slot. The callback unconditionally reads list/ref/template after the common error prefix.
    public static byte[] Rejected(LocalPotionUseRequest use)=>new PacketWriter(16).U8(0).U16(0).U8(use.List)
        .U32(use.NativeReference).U32(use.TemplateId).U32(0).Bytes();
}
