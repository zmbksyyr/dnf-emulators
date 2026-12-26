namespace Serve100.Protocol;

public readonly record struct LocalRaidMapOrder(bool Remove,byte Marker,int Node);
public sealed record LocalRaidRoom(byte Squad,uint Dungeon,ushort[] Actors,uint Coins);

public static partial class LocalRaidPackets
{
    public const ushort MapOrderRequest=1634,MapOrderNotice=1786,ParticipationOpcode=571,SquadStatusOpcode=621;

    // CN100 LateRaidBoard100. C1634 的三个字段均为 32 位，N1786 多带团本类型和子类型。
    public static LocalRaidMapOrder ReadMapOrder(byte type,ReadOnlySpan<byte> body)
    {
        if(body.Length is not (12 or 16)||body[12..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid raid map order length");
        var r=new PacketReader(body);
        var operation=r.U32();var marker=r.U32();int node=r.I32();
        if(operation>1||node<0||type is not (2 or 3 or 6 or 7)||marker>=(type==6?8u:3u))
            throw new ProtocolException("Invalid raid map order");
        return new(operation==1,(byte)marker,node);
    }
    public static byte[] MapOrder(byte type,LocalRaidMapOrder order)=>new PacketWriter(17)
        .U8(type).U32(1).U32(order.Remove?1u:0u).U32(order.Marker).I32(order.Node).Bytes();

    public static byte[] Participation(IReadOnlyList<(LocalRaidRoom Room,byte Operation)> changes)
    {
        var w=new PacketWriter().U8(checked((byte)changes.Count));
        foreach(var (room,operation) in changes)
        {
            w.U32(room.Dungeon).U8(operation).U8(checked((byte)room.Actors.Length));
            foreach(var actor in room.Actors)w.U16(Actor(actor));
        }
        return w.Bytes();
    }

    public static byte[] SquadStatus(IReadOnlyList<LocalRaidRoom> rooms)
    {
        var w=new PacketWriter().U8(checked((byte)rooms.Count(r=>r.Squad!=0)));
        foreach(var room in rooms.Where(r=>r.Squad!=0))
        {
            w.U16(room.Squad).U8(checked((byte)room.Actors.Length));
            foreach(var actor in room.Actors)w.U16(Actor(actor));
            w.U32(room.Coins).U32(0).U8(0);
        }
        return w.Bytes();
    }
}
