using System.Collections.Immutable;
using PvfLib;

namespace Dnf100.Multiplayer.Raids;

internal readonly record struct OzmaRoomCell(int X,int Y);
internal sealed record OzmaRaidMap(int Id,string Resource,ImmutableArray<int> BossMonsters);
internal sealed record OzmaRaidRoom(OzmaRoomCell Cell,string Kind,ImmutableArray<int> Maps);
internal sealed record OzmaRaidWarp(OzmaRoomCell Source,OzmaRoomCell Destination,bool SourceIsRoom,bool DestinationIsRoom);
internal sealed record OzmaRaidBossRequirement(int Template,int Count);
internal readonly record struct NativeOzmaBossActor(ushort Id,int Template);

internal sealed record OzmaRaidMaze(int Ordinal,int Width,int Height,string Greed,
    ImmutableArray<OzmaRoomCell> Starts,ImmutableArray<OzmaRoomCell> Bosses,ImmutableArray<OzmaRaidRoom> Rooms,
    ImmutableArray<OzmaRaidWarp> Warps,ImmutableArray<OzmaRaidBossRequirement> Hunt)
{
    internal IEnumerable<int> StartMaps=>Rooms.Where(room=>Starts.Contains(room.Cell)).SelectMany(room=>room.Maps);
    internal IEnumerable<int> BossMaps=>Rooms.Where(room=>Bosses.Contains(room.Cell)).SelectMany(room=>room.Maps);
    internal bool MatchesEntrance(NativeDungeonRoom entrance)=>Rooms.Any(room=>room.Cell==new OzmaRoomCell(entrance.X,entrance.Y)&&
        Starts.Contains(room.Cell)&&room.Maps.Contains((int)entrance.Map));

    internal NativeOzmaBossActor[]? MatchLoadedBoss(NativeDungeonRoom room)
    {
        if(Hunt.IsEmpty||!Rooms.Any(r=>r.Cell==new OzmaRoomCell(room.X,room.Y)&&Bosses.Contains(r.Cell)&&r.Maps.Contains((int)room.Map)))
            return null;
        var actors=room.Actors.Where(actor=>!actor.Attached&&Hunt.Any(target=>target.Template==actor.Code))
            .Select(actor=>new NativeOzmaBossActor(actor.NativeId,checked((int)actor.Code))).OrderBy(actor=>actor.Id).ToArray();
        return MatchesTargets(actors)?actors:null;
    }

    internal bool MatchesTargets(IReadOnlyList<NativeOzmaBossActor> actors)=>!Hunt.IsEmpty&&actors.Count==Hunt.Sum(target=>target.Count)&&
        actors.All(actor=>actor.Id is >0 and <ushort.MaxValue)&&actors.Select(actor=>actor.Id).Distinct().Count()==actors.Count&&
        Hunt.All(target=>actors.Count(actor=>actor.Template==target.Template)==target.Count);
}

internal sealed record OzmaRaidRoomSource(string DungeonResource,ImmutableArray<OzmaRaidMaze> Mazes);

// Like the ServerS5A9 raid catalog, resolve the explicit DGN and MAP indices
// separately from the ordinary dungeon loader. Preserve authored warp cells
// that are outside the layout as script operands, not traversable rooms.
internal sealed class OzmaRaidRoomReader(Cn20210930WorldResourceReader reader)
{
    private const string Root="contents/2021/ozma_raid/";
    private readonly Dictionary<int,OzmaRaidMap> maps=[];
    internal ImmutableArray<OzmaRaidMap> Maps=>maps.Values.OrderBy(map=>map.Id).ToImmutableArray();

    internal OzmaRaidRoomSource Read(int id,int phase)
    {
        CnDungeonDefinition dungeon=reader.ReadDungeon(id);
        string path=dungeon.Document.Source.Path;
        if(!path.StartsWith($"{Root}dungeon/raid/phase{phase}/",StringComparison.Ordinal)||dungeon.Mazes.IsEmpty)
            throw new InvalidDataException($"Ozma dungeon {id} is outside its ordinary raid phase");
        return new(path,dungeon.Mazes.Select(maze=>ReadMaze(id,maze)).ToImmutableArray());
    }

    private OzmaRaidMaze ReadMaze(int id,CnDungeonMaze native)
    {
        if(native.Size is not [>=1 and <=byte.MaxValue,>=1 and <=byte.MaxValue]||native.Greed is null)
            throw new InvalidDataException($"Ozma dungeon {id} has an invalid grid");
        int width=native.Size[0],height=native.Size[1];
        var rows=native.Greed.Replace("\r\n","\n",StringComparison.Ordinal).Split('\n');
        if(rows.Length!=height||rows.Any(row=>row.Length!=width*2))
            throw new InvalidDataException($"Ozma dungeon {id} grid dimensions differ from greed data");
        var rooms=native.MapSelections.Select(selection=>new OzmaRaidRoom(new(selection.X,selection.Y),selection.Kind,
            selection.Candidates.Select(candidate=>candidate.MapId).ToImmutableArray())).ToImmutableArray();
        if(rooms.IsEmpty||rooms.Any(room=>room.Cell.X<0||room.Cell.X>=width||room.Cell.Y<0||room.Cell.Y>=height||
            room.Kind is not ("map" or "boss")||room.Maps.IsEmpty||room.Maps.Any(map=>map<=0)||room.Maps.Distinct().Count()!=room.Maps.Length)||
            rooms.Select(room=>room.Cell).Distinct().Count()!=rooms.Length)
            throw new InvalidDataException($"Ozma dungeon {id} has incomplete or overlapping rooms");

        var starts=Cells(native.StartMap);var bosses=Cells(native.BossMap);
        if(starts.IsEmpty||bosses.IsEmpty||starts.Any(cell=>!rooms.Any(room=>room.Cell==cell))||
            bosses.Any(cell=>!rooms.Any(room=>room.Cell==cell&&room.Kind=="boss")))
            throw new InvalidDataException($"Ozma dungeon {id} has an unresolved entrance or boss room");
        var hunt=ReadHunt(native.RawFields);
        foreach(int map in rooms.SelectMany(room=>room.Maps).Distinct()) ReadMap(map);
        foreach(int mapId in rooms.Where(room=>bosses.Contains(room.Cell)).SelectMany(room=>room.Maps))
            if(hunt.Any(target=>maps[mapId].BossMonsters.Count(template=>template==target.Template)<target.Count))
                throw new InvalidDataException($"Ozma dungeon {id} boss hunt target is absent from map {mapId}");
        return new(native.Ordinal,width,height,native.Greed,starts,bosses,rooms,ReadWarps(native.RawFields,rooms),hunt);
    }

    private void ReadMap(int id)
    {
        if(maps.ContainsKey(id))return;
        var map=reader.ReadMap(id);
        string path=map.Document.Source.Path;
        if(!path.StartsWith(Root,StringComparison.Ordinal)||!path.EndsWith(".map",StringComparison.Ordinal))
            throw new InvalidDataException($"Ozma map {id} has an unrelated archive path");
        maps.Add(id,new(id,path,map.Monsters.Where(monster=>!monster.Dummy&&!monster.PresenceExcluded&&monster.TypeToken=="[boss]")
            .Select(monster=>monster.MonsterId).ToImmutableArray()));
    }

    private static ImmutableArray<OzmaRaidBossRequirement> ReadHunt(ImmutableArray<CnWorldField> fields)
    {
        var rules=Scope(fields,"[clear condition]","[/clear condition]");
        if(rules.IsEmpty)return [];
        if(rules.Any(row=>row.Tag!="[hunt boss]"||row.Values is not [{Type:0,Value:>0},{Type:0,Value:>0 and <=byte.MaxValue}]))
            throw new InvalidDataException("Unsupported Ozma boss completion condition");
        var targets=rules.Select(row=>new OzmaRaidBossRequirement(row.Values[0].Value,row.Values[1].Value)).ToImmutableArray();
        if(targets.Select(target=>target.Template).Distinct().Count()!=targets.Length||targets.Sum(target=>target.Count)>byte.MaxValue)
            throw new InvalidDataException("Ozma boss hunt repeats or exceeds the native target roster");
        return targets;
    }

    private static ImmutableArray<OzmaRaidWarp> ReadWarps(ImmutableArray<CnWorldField> fields,ImmutableArray<OzmaRaidRoom> rooms)
    {
        var rules=Scope(fields,"[warp map condition]","[/warp map condition]");
        var result=ImmutableArray.CreateBuilder<OzmaRaidWarp>();
        for(int i=0;i<rules.Length;i+=2)
        {
            if(i+1>=rules.Length||rules[i].Tag!="[source grid pos]"||rules[i+1].Tag!="[dest grid pos]"||
                rules[i].Values is not [{Type:0} sx,{Type:0} sy]||rules[i+1].Values is not [{Type:0} dx,{Type:0} dy])
                throw new InvalidDataException("Unsupported Ozma maze warp rule");
            var source=new OzmaRoomCell(sx.Value,sy.Value);var destination=new OzmaRoomCell(dx.Value,dy.Value);
            result.Add(new(source,destination,rooms.Any(room=>room.Cell==source),rooms.Any(room=>room.Cell==destination)));
        }
        return result.ToImmutable();
    }

    private static ImmutableArray<CnWorldField> Scope(ImmutableArray<CnWorldField> fields,string open,string close)
    {
        var starts=fields.Select((field,index)=>(field,index)).Where(row=>row.field.Tag==open).Select(row=>row.index).ToArray();
        var ends=fields.Select((field,index)=>(field,index)).Where(row=>row.field.Tag==close).Select(row=>row.index).ToArray();
        if(starts.Length==0&&ends.Length==0)return [];
        if(starts is not [var first]||ends is not [var last]||last<=first)
            throw new InvalidDataException("Malformed Ozma room scope "+open);
        return fields.Slice(first+1,last-first-1);
    }

    private static ImmutableArray<OzmaRoomCell> Cells(ImmutableArray<int> values)
    {
        if(values.Length%2!=0)throw new InvalidDataException("Malformed Ozma room coordinates");
        return values.Chunk(2).Select(pair=>new OzmaRoomCell(pair[0],pair[1])).ToImmutableArray();
    }
}
