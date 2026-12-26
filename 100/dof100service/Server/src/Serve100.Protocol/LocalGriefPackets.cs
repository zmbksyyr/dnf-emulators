namespace Serve100.Protocol;

public static class LocalGriefPackets
{
    // TOG_CLEAR_REWARD：毫秒、通关层、已入账的物品种类及各自总数。
    public static byte[] Clear(uint elapsed,ushort floor,IReadOnlyList<LocalDungeonCardRewardView> items)
    {
        var body=new PacketWriter(7+items.Count*8).U32(elapsed).U16(floor).U8(checked((byte)items.Count));
        foreach(var item in items)body.U32(item.TemplateId).U32(item.Quantity);
        return body.Bytes();
    }
}
