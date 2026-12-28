namespace Serve100.Protocol;

public static partial class LocalEntryPackets
{
    // N86/5，0x1434307F5。本版还要读地下城编号，旧版两字段包会漏掉地图名。
    public static byte[] DungeonPickupNotice(ushort actor,uint item,uint dungeon)
    {
        if(actor is 0 or ushort.MaxValue||item is 0 or uint.MaxValue||dungeon is 0 or uint.MaxValue)
            throw new ProtocolException("Invalid event dungeon pickup announcement");
        return new PacketWriter(11).U8(5).U16(actor).U32(item).U32(dungeon).Bytes();
    }

    // N86/11，0x143430559。先读塔主再读玩家。APC 名允许单字或空格，例如“安”和“真 : nezmi”。
    public static byte[] GriefNotice(ushort floor,string master,string player)=>TowerNotice(floor,master,player,52);
    public static byte[] DespairNotice(ushort floor,string master,string player)=>TowerNotice(floor,master,player,6);
    private static byte[] TowerNotice(ushort floor,string master,string player,byte tower)
    {
        if(floor is <1 or >100||string.IsNullOrWhiteSpace(master)||master.Any(char.IsControl))
            throw new ProtocolException("Invalid tower announcement");
        return String(new PacketWriter().U8(11).U16(floor).Block(CharacterEncoding.GetBytes(master)),player).U8(tower).Bytes();
    }

    // N86/12，0x14343061E。层数写死在客户端模板 0x11D41，不能用于其他塔的百层通关。
    public static byte[] PhantomDespairNotice(ushort floor,string player)
    {
        if(floor!=100)throw new ProtocolException("Only the final phantom tower floor has an announcement");
        return String(new PacketWriter().U8(12),player).Bytes();
    }
}
