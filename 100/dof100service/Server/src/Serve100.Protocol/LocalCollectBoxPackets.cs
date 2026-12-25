namespace Serve100.Protocol;

public static class LocalCollectBoxPackets
{
    public static (byte Group,ushort Slot,uint Item) Read(ushort opcode,ReadOnlySpan<byte> body)
    {
        if(body.Length!=(opcode switch {1015=>1,1016 or 1018=>8,1017=>5,_=>-1}))
            throw new ProtocolException("Invalid collection request size");
        var r=new PacketReader(body);
        byte group=r.U8();
        ushort slot=0;
        if(opcode is 1016 or 1018)
        {
            if(r.U8()!=0)throw new ProtocolException("Collection source must be in the ordinary bag");
            slot=r.U16();
        }
        uint item=opcode==1015?0:r.U32();
        r.End();
        return (group,slot,item);
    }
    public static byte[] Ack(ushort opcode,byte group,bool success)=>success
        ?opcode==1015?[1,group]:[1]
        :[0,opcode==1017?(byte)21:(byte)95,0];

    // 同版空页 N1018：主题、启用、剩余秒、长期、数量。非空按主题格位顺序追加物品 ID。
    public static byte[] Page(byte group,bool active,IReadOnlyList<uint> items)
    {
        var w=new PacketWriter().U8(group).U8(active?(byte)1:(byte)0).U32(0).U8(1).U8(checked((byte)items.Count));
        foreach(uint item in items)w.U32(item);
        return w.Bytes();
    }
}
