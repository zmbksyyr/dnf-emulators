using System.Buffers.Binary;
using System.Collections.Immutable;
using PvfLib;

namespace Dnf100.Multiplayer.Raids;

internal sealed class RaidBattleCamp100
{
    private readonly record struct Bounds(int X,int Y,int Width,int Height)
    {
        internal bool Contains(int x,int y)=>x>=X&&y>=Y&&x<X+Width&&y<Y+Height;
    }
    private readonly ImmutableArray<Bounds> movement;
    private readonly HashSet<int> npcs;
    internal RaidWaitingRoom Room {get;}
    internal ushort X {get;}
    internal ushort Y {get;}

    private RaidBattleCamp100(RaidWaitingRoom room,ushort x,ushort y,ImmutableArray<Bounds> movement,HashSet<int> npcs)
    {Room=room;X=x;Y=y;this.movement=movement;this.npcs=npcs;}

    internal bool Contains(ushort x,ushort y)=>movement.Any(area=>area.Contains(x,y));
    internal bool HasNpc(int npc)=>npcs.Contains(npc);

    internal static RaidBattleCamp100 Read(Cn20210930WorldResourceReader reader,RaidWaitingRoom camp,int staging,int worldMap)
    {
        var town=reader.ReadTown(camp.Town);
        var destination=town.Areas.Single(row=>row.Id==camp.Area);
        if(destination.AreaType!="[dungeon gate]"||!destination.TypeArguments.SequenceEqual([worldMap]))
            throw new InvalidDataException("The raid battle camp must own the authored dungeon selector");
        var from=reader.ReadMapPath(town.Areas.Single(row=>row.Id==staging).MapPath);
        var forward=from.TownTransitions.Single(row=>row.TownId==camp.Town&&row.AreaId==camp.Area);
        var map=reader.ReadMapPath(destination.MapPath);
        var back=map.TownTransitions.Single(row=>row.TownId==camp.Town&&row.AreaId==staging);
        if(forward.Width<=0||forward.Height<=0||back.Width<=0||back.Height<=0||
           map.VirtualMovableArea.IsEmpty||map.VirtualMovableArea.Length%4!=0)
            throw new InvalidDataException("The raid battle camp had no original entrance and walkable boundary");
        var movement=map.VirtualMovableArea.Chunk(4).Select(row=>new Bounds(row[0],row[1],row[2],row[3])).ToImmutableArray();
        if(movement.Any(row=>row.Width<=0||row.Height<=0))
            throw new InvalidDataException("The raid battle camp has invalid walking coordinates");

        int centerX=back.X+back.Width/2,centerY=back.Y+back.Height/2;
        var candidates=from area in movement
            let left=Math.Max(area.X,back.X)
            let top=Math.Max(area.Y,back.Y)
            let right=Math.Min(area.X+area.Width,back.X+back.Width)-1
            let bottom=Math.Min(area.Y+area.Height,back.Y+back.Height)-1
            where left<=right&&top<=bottom
            let x=Math.Clamp(centerX,left,right)
            let y=Math.Clamp(centerY,top,bottom)
            where x is >=0 and <=short.MaxValue&&y is >=0 and <=short.MaxValue
            orderby Math.Abs(x-centerX)+Math.Abs(y-centerY)
            select (X:(ushort)x,Y:(ushort)y);
        if(candidates.Select(point=>((ushort X,ushort Y)?)point).FirstOrDefault() is not {} spawn)
            throw new InvalidDataException("The raid battle camp entrance does not overlap a traversable area");
        var npcs=new HashSet<int>();
        var tokens=map.Document.Tokens;
        bool inNpcs=false;
        for(int i=0;i<tokens.Length;i++)
        {
            if(tokens[i].Reference=="[NPC]"){inNpcs=true;continue;}
            if(tokens[i].Reference=="[/NPC]"){inNpcs=false;continue;}
            if(inNpcs&&tokens[i].Type==0&&i+1<tokens.Length&&tokens[i+1].Reference is "[left]" or "[right]")
                npcs.Add(tokens[i].Value);
        }
        return new(camp,spawn.X,spawn.Y,movement,npcs);
    }
}

internal readonly record struct LateRaidTimer100(byte Kind,uint Owner,int Seconds);

internal sealed class LateRaidBoardChanges100
{
    internal readonly List<(uint Symbol,uint Value)> Symbols=[];
    internal readonly List<(int Dungeon,RaidDungeonState State)> Board=[];
    internal readonly List<(LateRaidTimer100 Timer,DateTimeOffset? Ends)> Timers=[];
    internal readonly HashSet<int> EjectDungeons=[];
    internal bool PhaseCleared;
}

internal readonly record struct OzmaGauge100(uint Current,uint Maximum,byte Transformed)
{
    internal OzmaGauge100(OzmaSanityStart100 start):this(checked((uint)start.Current),checked((uint)start.Maximum),0){}
}

internal static class LateRaidBoard100
{
    internal const ushort ParticipationOpcode=571,SquadStatusOpcode=621,MapOrderRequest=1634,MapOrderNotice=1786;
    internal const ushort DungeonOpcode=573,StateOpcode=574,TimerOpcode=583,RemainingOpcode=584;
    internal const ushort RoomEntryOpcode=1774,OzmaSanityOpcode=2066;

    internal static byte[] RoomEntry()=>[0,0];

    internal readonly record struct MapOrder(bool Remove,byte Marker,int Node)
    {
        // CN100 N1786 selects the Sirocco/Ozma board by raid type. Subtype 1
        // reads the same three u32s written by C1634. Both readers erase on 1.
        internal byte[] Notice(byte raidType)
        {
            byte[] body=new byte[17];
            body[0]=raidType;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1),1);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(5),Remove?1u:0u);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(9),Marker);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(13),Node);
            return body;
        }
    }

    internal static MapOrder? ReadMapOrder(byte raidType,ReadOnlySpan<byte> body)
    {
        if(raidType is not (6 or 7)||body.Length is not (12 or 16)||body[12..].IndexOfAnyExcept((byte)0)>=0)return null;
        uint action=BinaryPrimitives.ReadUInt32LittleEndian(body);
        uint marker=BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
        int node=BinaryPrimitives.ReadInt32LittleEndian(body[8..]);
        // The two original menu loops expose eight Sirocco marker slots and three Ozma slots.
        if(action>1||marker>=(raidType==6?8u:3u)||node<0)return null;
        return new(action==1,(byte)marker,node);
    }

    internal static byte[] SquadStatus(IEnumerable<(byte Squad,int Coins,ushort[] Actors)> rooms)
    {
        var rows=rooms.Where(row=>row.Squad!=0).ToArray();
        using var stream=new MemoryStream();
        using var writer=new BinaryWriter(stream);
        writer.Write(checked((byte)rows.Length));
        foreach(var row in rows)
        {
            writer.Write((ushort)row.Squad);
            writer.Write(checked((byte)row.Actors.Length));
            foreach(ushort actor in row.Actors)writer.Write(actor);
            writer.Write(checked((uint)row.Coins));
            writer.Write(0u); // No separate monster HP report for these board rows.
            writer.Write((byte)0);
        }
        return stream.ToArray();
    }

    internal static byte[] OzmaSanity(params (ushort Actor,OzmaGauge100 Gauge)[] rows)
    {
        var body=new byte[4+13*rows.Length];
        BinaryPrimitives.WriteInt32LittleEndian(body,rows.Length);
        for(int i=0;i<rows.Length;i++)
        {
            var row=body.AsSpan(4+i*13);
            BinaryPrimitives.WriteUInt32LittleEndian(row,rows[i].Actor);
            BinaryPrimitives.WriteUInt32LittleEndian(row[4..],rows[i].Gauge.Current);
            BinaryPrimitives.WriteUInt32LittleEndian(row[8..],rows[i].Gauge.Maximum);
            row[12]=rows[i].Gauge.Transformed;
        }
        return body;
    }

    // 100 N2066 has a single byte after each pair of gauge values. Cipher
    // padding follows the entire table, including packets with multiple actors.
    internal static Dictionary<ushort,OzmaGauge100>? ReadSanity(ReadOnlySpan<byte> body)
    {
        if(body.Length<4)return null;
        uint count=BinaryPrimitives.ReadUInt32LittleEndian(body);
        if(count is 0 or >64)return null;
        int length=4+13*(int)count;
        if(body.Length<length||body.Length-length>15||body[length..].IndexOfAnyExcept((byte)0)>=0)return null;
        var rows=new Dictionary<ushort,OzmaGauge100>();
        for(int at=4;at<length;at+=13)
        {
            var row=body[at..];
            uint id=BinaryPrimitives.ReadUInt32LittleEndian(row);
            var value=new OzmaGauge100(BinaryPrimitives.ReadUInt32LittleEndian(row[4..]),BinaryPrimitives.ReadUInt32LittleEndian(row[8..]),row[12]);
            if(id is 0 or >=ushort.MaxValue||value.Maximum==0||value.Current>value.Maximum||value.Transformed>1||
               !rows.TryAdd((ushort)id,value))return null;
        }
        return rows;
    }

    internal static byte[] Participation(params (int Dungeon,byte Operation,ushort[] Actors)[] rows)
    {
        using var stream=new MemoryStream();
        using var writer=new BinaryWriter(stream);
        writer.Write(checked((byte)rows.Length));
        foreach(var row in rows)
        {
            writer.Write(checked((uint)row.Dungeon));
            writer.Write(row.Operation);
            writer.Write(checked((byte)row.Actors.Length));
            foreach(ushort actor in row.Actors)writer.Write(actor);
        }
        return stream.ToArray();
    }

    // The original 2.2 Ozma host emits setup with state 2, phase 0,
    // and one N573 row per authored dungeon.
    internal static byte[] FirstPhase()=>State(2,0);

    // The native 2.2 N574 payload puts the phase immediately after the
    // state, e.g. 02 01 and 03 01 in the r137 phase-two capture.
    internal static byte[] State(byte state,byte phase)=>[state,phase];

    internal static bool MatchesState(ReadOnlySpan<byte> body,byte state,byte phase)=>
        body.Length is >=2 and <=16&&body[0]==state&&body[1]==phase&&body[2..].IndexOfAnyExcept((byte)0)<0;

    // N583 reader 2d413c0 consumes an s8 kind, u32 owner, absolute end
    // in Unix seconds, and duration. Its start is derived as end-duration.
    internal static byte[] Timer(LateRaidTimer100 timer,DateTimeOffset ends)
    {
        var body=new byte[13];
        body[0]=timer.Kind;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1),timer.Owner);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(5),checked((uint)ends.ToUnixTimeSeconds()));
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(9),checked((uint)timer.Seconds));
        return body;
    }

    internal static byte[] Selector()
    {
        var body=new byte[47];
        // N27's empty count tables and three nonzero u16 fields match the
        // original 2.2 Ozma selection notification and normal projection.
        body[21]=1;body[23]=1;body[43]=1;
        return body;
    }

    internal static bool MatchesEnter(ReadOnlySpan<byte> body,NativeRaidLayout layout)=>
        body.Length is 25 or 32&&BinaryPrimitives.ReadUInt32LittleEndian(body)==layout.Dungeon&&
        (body[4]==0||body[4]==layout.Information[4])&&body[5..9].IndexOfAnyExcept((byte)0)<0&&
        BinaryPrimitives.ReadUInt16LittleEndian(body[9..]) is 0 or ushort.MaxValue&&body[11..].IndexOfAnyExcept((byte)0)<0;

    internal static byte[] Dungeon(int id,RaidDungeonState state)
    {
        var body=new byte[6];
        BinaryPrimitives.WriteInt32LittleEndian(body,id);
        body[5]=(byte)state;
        return body;
    }
}
