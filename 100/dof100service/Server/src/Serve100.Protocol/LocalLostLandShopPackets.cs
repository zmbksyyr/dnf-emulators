namespace Serve100.Protocol;

public static class LocalLostLandShopPackets
{
    public static ushort ReadAssembly(ReadOnlySpan<byte> body)
    {
        // 0x142DB5220 发送 7 字节，0x144AFDB30 的普通图纸在末尾多写 00 01。
        // 模式 1 首字段是另一类配方的编号，不能拿它当作背包槽位。
        if(body.Length is not (7 or 9))throw new ProtocolException("Assembly requires exactly one recipe request");
        var reader=new PacketReader(body);
        int slot=reader.I32();
        if(slot is <3 or >120||reader.U8()!=0||reader.U16()!=1||body.Length==9&&(reader.U8()!=0||reader.U8()!=1))
            throw new ProtocolException("Assembly requires an ordinary bag slot and one drawing");
        return (ushort)slot;
    }

    // The recipe callback reads a fixed 153-byte product core, like ACK21.
    public static byte[] Crafted(IReadOnlyList<(ushort Slot,uint Count)> costs,LocalCommerceItemView product)
        =>CraftResults(costs,[product]);

    // 0x1433BE9E0 先读 U8 个扣除行，再读文本类型和 U8 个产物行。
    // 制作判定失败也要确认实际扣料。无返还写零行，有返还只写本次增量。
    public static byte[] CraftResults(IReadOnlyList<(ushort Slot,uint Count)> costs,IReadOnlyList<LocalCommerceItemView> products)
    {
        if(costs.Count is 0 or >byte.MaxValue||costs[0] is not (>=3 and <=120,1u)
            ||costs.Any(c=>c.Slot is 1 or 2||c.Count==0)||costs.Select(c=>c.Slot).Distinct().Count()!=costs.Count
            ||products.Count>byte.MaxValue)
            throw new ProtocolException("Assembly requires one drawing followed by distinct occupied slots");
        var writer=new PacketWriter(4+7*costs.Count+(ItemCore.Native+1)*products.Count).U8(1).U8((byte)costs.Count);
        foreach(var (slot,count) in costs)writer.U8(0).U16(slot).U32(count);
        writer.U8(0).U8((byte)products.Count);
        foreach(var product in products)
            writer.U8(0).Raw(LocalCommercePackets.Item119(product)).Raw(new byte[ItemCore.Native-ItemCore.Legacy]);
        return writer.Bytes();
    }
}
