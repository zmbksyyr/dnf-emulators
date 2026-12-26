using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

public sealed record LocalValleyWireEnemy(byte Index,ushort Actor,uint Code,byte Rank,byte Level,ushort Time,ushort X,ushort Y,ushort Z);
public sealed record LocalValleyWireSlot(bool Taken,bool Open,uint Item,uint Count);

/// <summary>亡者峡谷各塔和祭坛的专用包体。字段顺序按 100 客户端的读取函数核对。</summary>
public static class LocalValleyTowerPackets
{
    public const ushort AltarBest=208,AltarPrize=209,AltarWave=210,AltarRoom=211,AltarRound=214,AltarInterval=215,
        DailyCount=537,AccountCount=1286,ClearFlag=1291,GriefResult=1255,DazzlementBox=1593,DazzlementResult=1595,
        DazzlementRoster=1596,GraveRoster=2052,GraveFloor=2053,CharacterBinding=1615;
    public const ushort AltarKill=255,AltarReady=258,AltarChoice=317,DazzlementClaim=1584,GraveExit=1892,GraveScore=1893;

    public static byte[] Count(uint dungeon,byte left)=>new PacketWriter(6).U32(dungeon).U8(left).U8(255).Bytes();
    public static byte[] GriefAccount(byte left,byte cap)=>[0,0,left,cap];
    public static byte[] GriefCleared(bool today)=>[52,today?(byte)1:(byte)0];
    /// <summary>悲叹之塔专用结算页。0/1267 在 100 客户端没有处理函数，发了也不会弹窗。</summary>
    public static byte[] Grief(uint elapsed,ushort floor,IReadOnlyList<(uint Item,uint Count)> prizes)
    {
        var writer=new PacketWriter(7+8*prizes.Count).U32(elapsed).U16(floor).U8(checked((byte)prizes.Count));
        foreach(var row in prizes)writer.U32(row.Item).U32(row.Count);
        return writer.Bytes();
    }

    // 祭坛房间用自己的地图头，怪物全部由 0/210 给出。
    // 种子之后第二个字节是建图标志。为 0 时客户端不读地图编号，随后用空地图加载而崩溃。
    public static byte[] Room(byte room,uint map,uint seed)=>new PacketWriter(15).U8(room).U8(0).U32(seed).U8(2).U8(1).U32(map).Raw([0,0,0]).Bytes();
    public static byte[] Interval(byte round,uint milliseconds)=>new PacketWriter(5).U8(round).U32(milliseconds).Bytes();
    public static byte[] Round(byte round)=>new PacketWriter(10).U8(1).U8(round).U32(0).U32(0).Bytes();
    /// <summary>末尾字段为 0 表示本房间最后一波：客户端只有收到 0 才会在清空怪物后开门，其余波次必须非 0。</summary>
    public static byte[] Wave(IReadOnlyList<LocalValleyWireEnemy> rows,bool last)
    {
        if(rows.Count is 0 or >ushort.MaxValue)throw new ProtocolException("Altar wave is empty");
        var writer=new PacketWriter(4+17*rows.Count).U16((ushort)rows.Count);
        foreach(var r in rows)writer.U8(r.Index).U16(r.Actor).U32(r.Code).U8(r.Rank).U8(r.Level).U16(r.Time).U16(r.X).U16(r.Y).U16(r.Z);
        return writer.U16(last?(ushort)0:(ushort)1).Bytes();
    }
    public static byte[] Best(uint elapsed,uint round,uint best,uint rounds)
        =>new PacketWriter(24).U32(elapsed).U32(round).U32(best).U32(round).U32(rounds).U32(0).Bytes();
    /// <summary>完成轮数、总轮数，随后四个队员各自的奖励列表。单人进场时自己固定在第一组；物品号 0 是金币。
    /// 自己这组一件都没有时奖励窗口会停在黑幕上不再关闭。</summary>
    public static byte[] Prize(byte round,byte rounds,IReadOnlyList<(uint Item,uint Count)> own)
    {
        if(own.Count is 0 or >10)throw new ProtocolException("Altar prize page needs one to ten entries");
        var writer=new PacketWriter().U8(round).U8(rounds).U8((byte)own.Count);
        foreach(var (item,count) in own)writer.U32(item).U32(count);
        return writer.U8(0).U8(0).U8(0).Bytes();
    }
    public static ushort[] ReadKills(ReadOnlySpan<byte> body)
    {
        if(body.Length<3||body.Length!=1+2*body[0])throw new ProtocolException("Altar kill list has an invalid length");
        var actors=new ushort[body[0]];
        for(int i=0;i<actors.Length;i++)actors[i]=BinaryPrimitives.ReadUInt16LittleEndian(body[(1+2*i)..]);
        return actors;
    }
    public static byte ReadChoice(ReadOnlySpan<byte> body)
        =>body.Length==1&&body[0] is 1 or 2?body[0]:throw new ProtocolException("Altar choice must be 1 or 2");
    public static void ReadEmpty(ReadOnlySpan<byte> body)
    {if(!body.IsEmpty)throw new ProtocolException("Valley request must be empty");}

    // 固定 30 字节名字，不带长度；截断时不能切断一个字。
    private static void Name(Span<byte> target,string name)
        =>Encoding.UTF8.GetEncoder().Convert(name,target,true,out _,out _,out _);
    public static byte[] GraveMembers(IReadOnlyList<(string Name,byte Best)> rows,ushort total,byte previous)
    {
        if(rows.Count>6)throw new ProtocolException("Grave tower has six weekly seats");
        var body=new byte[243];
        for(int i=0;i<rows.Count;i++)
        {
            Name(body.AsSpan(40*i,30),rows[i].Name);
            body[40*i+37]=rows[i].Best;
        }
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(240),total);
        body[242]=previous;
        return body;
    }
    /// <summary>角色绑定名单。客户端每收一次先清空全部名单；名字按长度前缀写入且必须短于 30 字节，与名册名字逐字相同才显示层数。</summary>
    public static byte[] GraveBinding(IReadOnlyList<(ushort Character,string Name)> rows)
    {
        if(rows.Count>6)throw new ProtocolException("Grave tower has six weekly seats");
        var body=new PacketWriter().U16((ushort)rows.Count);
        foreach(var row in rows)
        {
            var name=new byte[29];Name(name,row.Name);
            int length=Array.IndexOf(name,(byte)0);
            // 10 是 etc/dungeonetc/dungeonincountinfo.etc 中冥灵之塔的组号。
            body.U32(10).U16(row.Character).Block(name[..(length<0?29:length)]).U32(0);
        }
        return body.Bytes();
    }
    public static byte[] GraveCleared(string name,byte floor,byte best,ushort total,IEnumerable<(uint Item,ushort Count)> prizes)
    {
        var body=new byte[60];
        Name(body.AsSpan(0,30),name);
        body[36]=floor;body[37]=best;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(40),total);
        int slot=0;
        foreach(var (item,count) in prizes.Where(p=>p.Item!=0&&p.Count>0).Take(3))
        {
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(42+4*slot),item);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(54+2*slot++),count);
        }
        return body;
    }
    public static byte[] GraveResult(uint coin,IReadOnlyList<int> ranks)
    {
        if(ranks.Count!=6)throw new ProtocolException("Grave result has six rank rows");
        var writer=new PacketWriter(55).U8(1);
        for(int i=0;i<6;i++)
            if(ranks[i]>0)writer.U8((byte)i).U32(coin).U32((uint)ranks[i]);
            else writer.U8(255).U32(0).U32(0);
        return writer.Bytes();
    }
    public static void ReadScore(ReadOnlySpan<byte> body)
    {if(body.Length!=13)throw new ProtocolException("Grave score request must contain 13 bytes");}

    public static byte[] DazzlementCleared(uint elapsed,IReadOnlyList<(uint Item,uint Count)> prizes)
    {
        var writer=new PacketWriter(9+8*prizes.Count).U32(elapsed).U32(0).U8(checked((byte)prizes.Count));
        foreach(var row in prizes)writer.U32(row.Item).U32(row.Count);
        return writer.Bytes();
    }
    public static byte[] DazzlementMembers(IReadOnlyList<(string Name,bool Used)> rows)
    {
        var names=rows.Select(r=>Encoding.UTF8.GetBytes(r.Name)).ToArray();
        var writer=new PacketWriter(1+names.Sum(n=>5+n.Length)).U8(checked((byte)rows.Count));
        for(int i=0;i<names.Length;i++)writer.U32((uint)names[i].Length).Raw(names[i]).U8(rows[i].Used?(byte)1:(byte)0);
        return writer.Bytes();
    }
    /// <summary>领走的格子写 FFFFFFFF 占位，后面物品的下标不能移动。</summary>
    public static byte[] DazzlementWindow(uint depth,bool collectible,bool clearedToday,bool previousWeek,
        IReadOnlyList<LocalValleyWireSlot> slots,IReadOnlyList<(uint Item,uint Count,bool Taken)> items)
    {
        if(slots.Count!=4)throw new ProtocolException("Dazzlement window has four claim slots");
        var writer=new PacketWriter(14+10*4+8*items.Count).U8(3).U32(depth).U8(Flag(collectible)).U32(clearedToday?1u:0u).U8(Flag(previousWeek)).U8(4);
        foreach(var slot in slots)writer.U8(Flag(slot.Taken)).U8(Flag(slot.Open)).U32(slot.Item).U32(slot.Count);
        writer.U16(checked((ushort)items.Count));
        foreach(var item in items)writer.U32(item.Taken?uint.MaxValue:item.Item).U32(item.Taken?0:item.Count);
        return writer.Bytes();
        static byte Flag(bool value)=>value?(byte)1:(byte)0;
    }
    public static (int Index,int Item)[] ReadClaim(ReadOnlySpan<byte> body)
    {
        // 新版发送函数在前面多写 13 字节界面字段。
        if(body.Length==46)body=body[13..];
        if(body.Length!=33||body[0]!=4)throw new ProtocolException("Dazzlement claim must contain four slots");
        var rows=new (int,int)[4];
        for(int i=0;i<4;i++)rows[i]=(BinaryPrimitives.ReadInt32LittleEndian(body[(1+8*i)..]),BinaryPrimitives.ReadInt32LittleEndian(body[(5+8*i)..]));
        return rows;
    }
}
