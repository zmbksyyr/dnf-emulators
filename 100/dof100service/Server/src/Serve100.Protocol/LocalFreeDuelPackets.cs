namespace Serve100.Protocol;

public sealed record FreeDuelCreate(byte Preset,byte[] Title,ushort Map,byte[] Password,byte Kind,byte Difficulty);
public sealed record FreeDuelSeat(byte Slot,byte Team,ushort Actor,bool Ready,uint Kills);
public sealed record FreeDuelRoom(ushort Id,byte Preset,byte[] Title,ushort Map,bool Locked,
    byte State,byte Owner,byte Mode,FreeDuelSeat[] Seats);

/// <summary>CH251 原生自由房。与练习共用 C50、C52，房间列表仍按八个座位编码。</summary>
public static class LocalFreeDuelPackets
{
    public static FreeDuelCreate Create(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);
        byte preset=r.U8();
        byte[] title=preset==0?r.Block(128).ToArray():[];
        if(r.Remaining<5)throw new ProtocolException("Duel create fields are missing");
        ushort map=r.U16();
        byte[] password=Password(ref r);
        if(r.Remaining!=2)throw new ProtocolException("Duel create requires kind and difficulty");
        return new(preset,title,map,password,r.U8(),r.U8());
    }

    public static (ushort Id,byte[] Password) Join(ReadOnlySpan<byte> body)
    {
        if(body.Length<3)throw new ProtocolException("Duel join requires a room and password flag");
        var r=new PacketReader(body);
        ushort id=r.U16();
        var password=Password(ref r);
        r.End();
        return(id,password);
    }

    private static byte[] Password(ref PacketReader r)
    {
        byte flag=r.U8();
        if(flag==0)return [];
        if(flag!=1||r.Remaining<5)throw new ProtocolException("Invalid duel password flag or length");
        byte[] value=r.Block(8).ToArray();
        if(value.Length==0)throw new ProtocolException("Empty duel password");
        return value;
    }

    public static bool Valid(ushort opcode,ReadOnlySpan<byte> body)
    {
        try
        {
            return opcode switch
            {
                50=>Create(body).Preset<=16,
                51=>Join(body).Id!=0,
                52 or 59=>body.Length==2,
                53 or 54=>body.Length==1,
                55=>body.Length is 2 or 5 or 12 or 26,
                56=>body.Length==32,
                57=>body.IsEmpty,
                58=>body.Length is 70 or 78,
                _=>false
            };
        }
        catch(ProtocolException){return false;}
    }

    public static byte[] Rooms(IReadOnlyCollection<FreeDuelRoom> rooms)
    {
        var w=new PacketWriter().U16(checked((ushort)rooms.Count));
        foreach(var room in rooms)
        {
            w.U16(room.Id).U8(room.Preset);
            if(room.Preset==0)w.Block(room.Title);
            State(w,room);
            foreach(var seat in room.Seats)w.U8(seat.Team).U16(seat.Actor);
            w.U8(room.Locked?(byte)1:(byte)0).U32(0);
        }
        return w.Bytes();
    }

    private static PacketWriter State(PacketWriter w,FreeDuelRoom room)
        =>w.U8(room.State).U8(room.Owner).U16(room.Map).U8(room.Mode);
    public static byte[] Changed(FreeDuelRoom room)=>State(new PacketWriter(11).U16(room.Id),room).U32(0).Bytes();
    public static byte[] Seats(FreeDuelRoom room,params byte[] slots)
    {
        var w=new PacketWriter().U16(room.Id).U8(room.Mode).U8(checked((byte)slots.Length));
        foreach(byte i in slots)w.U8(i).U8(room.Seats[i].Team).U16(room.Seats[i].Actor);
        return w.Bytes();
    }
    // S51 0x1433C4830 自由房分支每座位各读准备标识和初始体力。
    public static byte[] Joined(FreeDuelRoom room)
    {
        var w=new PacketWriter(17).U8(1);
        foreach(var seat in room.Seats)w.U8(seat.Ready?(byte)1:(byte)0).U8(100);
        return w.Bytes();
    }
    // N47 0x143414C00。仅自由对战展示战果，积分、奖励与额外排名表均为空。
    public static byte[] Results(FreeDuelRoom room,byte winner)
    {
        var fighters=room.Seats.Where(s=>s.Actor!=ushort.MaxValue&&s.Team<=2)
            .OrderByDescending(s=>s.Slot==winner)
            .ThenByDescending(s=>room.Mode==2&&winner!=255&&s.Team==room.Seats[winner].Team)
            .ThenByDescending(s=>s.Kills).ToArray();
        var w=new PacketWriter().U8(winner).U32(0).U8(0).U32(0).U8((byte)fighters.Length);
        foreach(var s in fighters)
            w.U16(s.Actor).U32(0).U8(0).U32(0).U32(0).U32(0).U32(s.Kills);
        return w.U16(0).U16(ushort.MaxValue).U32(0).U8(winner==255?(byte)1:(byte)0).U8(0).U32(0).U8(0).Bytes();
    }
}
