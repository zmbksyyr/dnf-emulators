namespace Serve100.Protocol;

public static partial class LocalEquipmentNoticePackets
{
    // C25 的两种成功播报。/10 多一个成功标记，/17 按强化值是否为零切换模板。
    public static byte[] Drawing(ushort actor,uint product,byte level)
        =>new PacketWriter(9).U8(10).U8(1).U16(actor).U32(product).U8(level).Bytes();

    public static byte[] Compound(ushort actor,uint product,byte level)
        =>new PacketWriter(8).U8(17).U16(actor).U32(product).U8(level).Bytes();

    // 0x14342F60F 仅在成功时读取两个长度小于 32 字节的字符串。
    // 0x9941 的两个 %s 与线上顺序相反。保留调用方提供的原始字段，不推测其身份。
    public static byte[] SpecialUpgrade(ushort actor,LocalBagItemView equipment,
        ReadOnlySpan<byte> firstText,ReadOnlySpan<byte> secondText)
    {
        if(firstText.Length is 0 or >=32 || secondText.Length is 0 or >=32 || equipment.Reinforcement>31)
            throw new ProtocolException("Invalid special upgrade announcement");
        var writer=Header(30,actor,equipment,true).U8(equipment.Reinforcement);
        Options(writer,equipment.Raw119);
        return writer.U32(equipment.Amalgamation).Block(secondText).Block(firstText).Bytes();
    }
}
