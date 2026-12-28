namespace Serve100.Protocol;

// 100CN 0x143513B89 起的普通强化直播。创建请求末字节和 N497 标题后的字节均为房间类型。
public static class LocalUpgradeRoomPackets
{
    public const ushort Create=568,Close=569,Join=570,Leave=571,Gift=572,Display=580,Start=581,Cancel=582,Message=583;
    public static readonly ushort[] Commands=[Create,Close,Join,Leave,Gift,Display,Start,Cancel,Message];
    public sealed record Request(ushort First=0,ushort Second=0,uint Item=0,byte[]? Text=null,uint Gold=0,uint Cubes=0);
    public static Request Read(ushort opcode,ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);
        switch(opcode)
        {
            case Create when body.Length==5&&body[4]==0:
            case Join when body.Length==4:
                return new(r.U16(),r.U16());
            case Display when body.Length==6:
                uint item=r.U32();
                return new(r.U16(),Item:item);
            case Message when body.Length>=4:
                byte[] text=r.Block(256).ToArray();
                r.End();
                return new(Text:text);
            case Gift when body.Length>=1&&body.Length==1+8*body[0]:
                // C572 没有房间号。0x1434D66A0 只发送输入了正数的行。
                int count=r.U8();
                uint gold=0,cubes=0;
                for(int i=0;i<count;i++)
                {
                    uint id=r.U32(),amount=r.U32();
                    if(id==0&&gold==0&&amount!=0)gold=amount;
                    else if(id==3037&&cubes==0&&amount!=0)cubes=amount;
                    else return new();
                }
                return new(Gold:gold,Cubes:cubes);
            case Close or Leave or Start or Cancel when body.IsEmpty:
                return new();
            default: throw new ProtocolException("Invalid upgrade room request");
        }
    }

    public readonly record struct Room(ushort Master,uint Town,byte Area,ushort X,ushort Y,byte State,uint Item,byte Level);
    // 一个角色只能主持一个房间。在线角色编号同时作为房间编号，两处字段都要写入。
    private static PacketWriter Identity(PacketWriter w,Room room)=>w.U16(room.Master).U16(room.Master);
    private static PacketWriter Position(PacketWriter w,Room room)
        =>Identity(w,room).U32(room.Town).U8(room.Area).U16(room.X).U16(room.Y);
    public static byte[] Created(Room room)=>Position(new(),room).U8(0).Bytes();
    public static byte[] Closed(Room room)=>Identity(new(),room).Bytes();
    public static byte[] Displayed(Room room)=>Identity(new(),room).U32(room.Item).U8(room.Level).Bytes();
    // N504 只更新房间记录。N14 列表 30 在当前观众窗口创建独立的装备对象（0x1434345E0）。
    public static byte[] Preview(LocalBagItemView item)
        =>new PacketWriter(3+ItemCore.Width).U8(30).U16(1)
            .Raw(ItemCore.Widen(LocalAssetsPackets.ItemRow(item with {Slot=0}))).Bytes();
    public static byte[] Donated(ushort room,byte[] name,uint item,uint count)
        =>new PacketWriter().U16(room).Block(name).U32(item).U32(count).Bytes();
    // 0x1434D6DD0 需两行才能初始化捐赠框，零余额也保留对应模板。
    public static byte[] Balance(ushort room,uint gold,uint cubes)
        =>new PacketWriter().U16(room).U8(2).U32(0).U32(gold).U32(3037).U32(cubes).Bytes();
    public static byte[] Info(Room room,byte[] message,ushort[] spectators)
    {
        var w=new PacketWriter().U16(room.Master).U8(room.State).U16(room.Master).Block(message).U8(0).U16((ushort)spectators.Length);
        foreach(var actor in spectators)w.U16(actor);
        return w.Bytes();
    }
    public static byte[] List(Room[] rooms)
    {
        var w=new PacketWriter().U16(checked((ushort)rooms.Length));
        foreach(var room in rooms)Position(w.U8(0).U8(0),room).U8(room.State).U32(room.Item).U8(room.Level);
        return w.Bytes();
    }
    public static byte[] Result(Room room,byte result,byte level)
        =>new PacketWriter().U16(room.Master).U8(result).U32(room.Item).U8(level).U8(0).U8(0).Bytes();
}
