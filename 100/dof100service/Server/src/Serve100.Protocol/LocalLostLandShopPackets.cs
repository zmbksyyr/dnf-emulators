namespace Serve100.Protocol;

public static class LocalLostLandShopPackets
{
    public static ushort ReadAssembly(ReadOnlySpan<byte> body)
    {
        if(body.Length!=9)throw new ProtocolException("Assembly requires exactly one recipe request");
        var reader=new PacketReader(body);
        int slot=reader.I32();
        if(slot is <3 or >120||reader.U8()!=0||reader.U16()!=1||reader.U8()!=0||reader.U8()!=1)
            throw new ProtocolException("Assembly requires an ordinary bag slot and one drawing");
        return (ushort)slot;
    }

    // The recipe callback reads a fixed 153-byte product core, like ACK21.
    public static byte[] Assembled(IReadOnlyList<ushort> consumedSlots,LocalCommerceItemView product)
    {
        if(consumedSlots.Count!=4||consumedSlots[0] is <3 or >120||consumedSlots.Any(slot=>slot<3)
            ||consumedSlots.Distinct().Count()!=4)
            throw new ProtocolException("Assembly requires a drawing and three different fragments");
        var writer=new PacketWriter(186).U8(1).U8(4);
        foreach(ushort slot in consumedSlots)writer.U8(0).U16(slot).U32(1);
        return writer.U8(0).U8(1).U8(0).Raw(LocalCommercePackets.Item119(product))
            .Raw(new byte[ItemCore.Native-ItemCore.Legacy]).Bytes();
    }
}
