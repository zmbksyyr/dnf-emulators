namespace Serve100.Protocol;

// 典藏 1.7 GuildRpsCN / GuildFestivalCN. C1776 和 C1777 都有 13 字节客户端前缀。
public static class LocalGuildFestivalPackets
{
    public static bool ReadGame(ReadOnlySpan<byte> body,out uint action,out ushort argument)
    {
        action=0;argument=0;
        if(body.Length!=25)return false;
        var reader=new PacketReader(body[13..]);
        uint position=reader.U32();
        action=reader.U32();argument=reader.U16();
        return reader.U16()==0&&action is >=1 and <=6&&(action==1||position==0)
            &&(action is not (2 or 4)||argument==0)&&(action!=6||argument<=2);
    }
    public static byte[] Status(int plays,int wins,int dances,uint state,long until)
        =>new PacketWriter(11).U8((byte)plays).U8((byte)wins).U8((byte)dances).U32(state).U32(checked((uint)until)).Bytes();
    public static byte[] Dance(uint reward,int count)=>new PacketWriter(13).U8(1).U32(reward).U32((uint)count).U32(0).Bytes();
    public static byte[] Ack(uint action)=>new PacketWriter(9).U8(1).U32(action).U32(0).Bytes();
    public static byte[] Lobby(ushort number,ushort owner,string name,IReadOnlyList<ushort> guests)
    {
        var writer=new PacketWriter().U16(number).U8(3).U16(owner).Block(LocalGuildPackets.Encode(name)).U8(2).U16((ushort)guests.Count);
        foreach(var id in guests)writer.U16(id);
        return writer.Bytes();
    }
    public static byte[] Roster(ushort owner)
    {
        var writer=new PacketWriter(42).U16(0);
        for(int i=1;i<=20;i++)writer.U16(owner);
        return writer.Bytes();
    }
    public static byte[] Turn(int turn,ushort owner)=>new PacketWriter(4).U16((ushort)turn).U16(owner).Bytes();
    public static byte[] Result(int turn,int result,ushort hand,int rival)
        =>new PacketWriter(12).U8(0).U16((ushort)turn).U8(0).U32(uint.MaxValue).U16((ushort)result).U8((byte)hand).U8((byte)rival).Bytes();
    public static byte[] Prize(uint item,int count)
        =>new PacketWriter(12).U8(1).U16(0).U8((byte)count).U32(count==0?uint.MaxValue:item).U32(0).Bytes();
}
