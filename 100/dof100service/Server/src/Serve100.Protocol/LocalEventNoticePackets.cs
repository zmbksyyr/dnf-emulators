namespace Serve100.Protocol;

// N86 分支号只用于编解码。调用方还要从已完成的事件取得收件范围和真实结算数据。
public static class LocalEventNoticePackets
{
    public const uint GunnerBox=2680708;

    // 0x143430C0B、0x143430D82、0x143431007 的字段相同，场景与文字不同。
    public static byte[] FemaleGunnerGift(ushort actor)=>Item(9,actor,GunnerBox).Bytes();
    public static byte[] CongratulateItem(ushort actor,uint item)=>Item(19,actor,item).Bytes();
    public static byte[] AcquiredItem(ushort actor,uint item)=>Item(24,actor,item).Bytes();

    // 0x14343071B。0/1 使用倒沙奖励文字，2 才启用装满沙漏的分支。
    public static byte[] Hourglass(byte stage,ushort value,string player)
    {
        if(stage>2||stage!=2&&value!=0)throw new ProtocolException("Invalid hourglass reward");
        return new PacketWriter().U8(16).U8(stage).U16(value).Block(LocalEntryPackets.NameBytes(player)).Bytes();
    }

    // 0x143430F4C 的读取为 U16，26 的 0x1434310F6 为 U32。21、25 是本人结算。
    public static byte[] BurningFatigue(ushort chargedGold)=>chargedGold>0
        ?new PacketWriter(3).U8(21).U16(chargedGold).Bytes()
        :throw new ProtocolException("Burning fatigue requires a gold charge");
    public static byte[] ReservedLeave()=>[23];
    public static byte[] JoannTicket()=>[25];
    public static byte[] DoubleGift(uint ordinal)=>ordinal is >0 and <=int.MaxValue
        ?new PacketWriter(5).U8(26).U32(ordinal).Bytes()
        :throw new ProtocolException("Invalid customer ordinal");

    // 0x143431190。补给批次后跟数量，每项两个 U32。
    public static byte[] Supply(uint batch,ReadOnlySpan<(uint Id,uint Count)> rows)
    {
        var w=new PacketWriter().U8(27).U32(batch).U32((uint)rows.Length);
        foreach(var row in rows)w.U32(row.Id).U32(row.Count);
        return w.Bytes();
    }

    public static byte[] FeaturedItem(ushort actor,uint item,bool effect)=>Item(31,actor,item).U8(effect?(byte)1:(byte)0).Bytes();

    // 0x14126BA30 先清空角色的 11 个槽位，再按索引装载。本分支不能用来代发文本。
    public static byte[] ActorSlots(ushort actor,byte mode,ReadOnlySpan<(byte Index,uint Value)> rows)
    {
        if(rows.Length>11)throw new ProtocolException("Too many actor slots");
        var w=Actor(32,actor).U8(mode).U8((byte)rows.Length);
        int mask=0;
        foreach(var row in rows)
        {
            if(row.Index>=11||(mask&(1<<row.Index))!=0)throw new ProtocolException("Invalid actor slot");
            mask|=1<<row.Index;
            w.U8(row.Index).U32(row.Value);
        }
        return w.Bytes();
    }

    // 0x1404D2FD0 的两个分支各自消费 0x11E1ADCC 和 0x11E1ADCD。
    public static byte[] EventValue(uint value)=>new PacketWriter(5).U8(33).U32(value).Bytes();
    public static byte[] ActorEventValue(ushort actor,byte value)=>Actor(34,actor).U8(value).Bytes();

    private static PacketWriter Item(byte kind,ushort actor,uint item)=>item is 0 or uint.MaxValue
        ?throw new ProtocolException("Invalid event reward"):Actor(kind,actor).U32(item);
    private static PacketWriter Actor(byte kind,ushort actor)=>actor is 0 or ushort.MaxValue
        ?throw new ProtocolException("Invalid event actor"):new PacketWriter().U8(kind).U16(actor);
}
