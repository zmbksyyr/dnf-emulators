namespace Serve100.Protocol;

// 装备修理（单件/全部）请求解析与回复构造。
public sealed record LocalEquipmentRepairRequest(byte List,ushort Slot,ushort Npc,ushort Mode,byte Quick);
public static class LocalEquipmentRepairPackets
{
    public static LocalEquipmentRepairRequest Read(ReadOnlySpan<byte> body)
    {
        // 100CN Linus, 130045 frame 284. The trailing eight bytes are
        // reserved. Do not treat arbitrary trailing data as an ordinary repair.
        if(body.Length==16&&body[8..].IndexOfAnyExcept((byte)0)<0)body=body[..8];
        if(body.Length!=8)throw new ProtocolException("Native NPC equipment repair requires all eight bytes");
        var reader=new PacketReader(body);
        var request=new LocalEquipmentRepairRequest(reader.U8(),reader.U16(),reader.U16(),reader.U16(),reader.U8());reader.End();
        if(request.List is not (0 or 3))throw new ProtocolException("Equipment repair inventory is unsupported");
        return request;
    }
    public static void ReadAll(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (3 or 8) || body.Length==8 && body[3..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Native full equipment repair requires all three bytes");
    }
    public static byte[] Repaired(uint gold,byte list,ushort slot)=>new PacketWriter().U8(1).U32(gold).U8(list).U16(slot).U16(0).Bytes();
}
