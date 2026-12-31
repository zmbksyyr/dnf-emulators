using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private sealed record HopeMap(byte Area,ushort Mission,bool Paid,ImmutableArray<byte> Next);

    internal static ImmutableArray<LocalDungeonDefinition> BuildOperationHope(string world,string dungeon,string info,
        string counts,Func<uint,string> readMap,Func<uint,bool> knownMonster)
    {
        var selector=ParseSkySelector(world);
        if(selector is not [{Dungeon:LocalOperationHope.Dungeon,Quest:LocalOperationHope.Quest,InProgress:false}]
            ||Scalar(dungeon,"operation hope dungeon",0)!=1||Scalar(dungeon,"continuous dungeon",0)!=1
            ||Scalar(dungeon,"difficulty",-1)!=LocalOperationHope.Difficulty
            ||Scalar(dungeon,"designate dungeon difficulty",-1)!=LocalOperationHope.Difficulty
            ||Scalar(dungeon,"minimum required level",-1)!=LocalOperationHope.MinimumLevel
            ||Scalar(info,"fatigue value",-1)!=LocalOperationHope.Fatigue||Scalar(info,"need fatigue",-1)!=LocalOperationHope.Fatigue)
            throw new InvalidDataException("Operation Hope entrance or fatigue rules changed");
        var rate=Numbers(Section(info,"hidden boss appear rate"));
        if(rate is not [>=0,>0 and <=uint.MaxValue]||rate[0]>rate[1])
            throw new InvalidDataException("Invalid Operation Hope hidden boss appear rate");
        CheckHopeLimits(counts);
        var areaMaps=new Dictionary<uint,HopeMap>();
        var missions=Numbers(Block(info,"mission info list"));
        if(!missions.SequenceEqual(Enumerable.Range(6171,9).Select(x=>(long)x)))
            throw new InvalidDataException("Operation Hope mission list changed");
        foreach(var row in Matches(info,@"^\[area\]\s*(\d+)\s*(.*?)^\[/area\]"))
        {
            byte area=Width(Number(row.Groups[1].Value));
            string body=row.Groups[2].Value;
            if(area>=missions.Length||Numbers(Block(body,"mission")) is not [var mission,0]||missions[area]!=mission)
                throw new InvalidDataException("Operation Hope area has no matching mission");
            foreach(var map in Matches(body,@"^\[map\]\s*(\d+)\s*(.*?)^\[/map\]"))
            {
                uint id=checked((uint)Number(map.Groups[1].Value));
                var next=Numbers(Block(map.Groups[2].Value,"next area",optional:true)).Select(Width).ToImmutableArray();
                long paid=Scalar(readMap(id),"Use Fatigue",0);
                if(paid is not (0 or 1)||!areaMaps.TryAdd(id,new(area,(ushort)mission,paid==1,next)))
                    throw new InvalidDataException("Invalid Operation Hope area map");
            }
        }
        var warpText=Block(dungeon,"warp map condition");
        var warps=Matches(warpText,@"^\[source grid pos\]\s+(\d+)\s+(\d+)\s+\[dest grid pos\]\s+(\d+)\s+(\d+)")
            .Select(m=>new LocalDungeonWarp(Width(Number(m.Groups[1].Value)),Width(Number(m.Groups[2].Value)),
                Width(Number(m.Groups[3].Value)),Width(Number(m.Groups[4].Value)))).ToImmutableArray();
        var mazes=Matches(dungeon,@"^\[maze info\](.*?)(?=^\[maze info\]|\z)").ToArray();
        if(mazes.Length!=5||warps.Distinct().Count()!=12||warps.Length!=12)
            throw new InvalidDataException("Operation Hope needs five layouts and twelve area exits");
        var result=ImmutableArray.CreateBuilder<LocalDungeonDefinition>(mazes.Length);
        for(int i=0;i<mazes.Length;i++)
        {
            var source=mazes[i].Groups[1].Value;
            var parsed=ParseDefinition(LocalOperationHope.Dungeon,dungeon,readMap,knownMonster,i,mainline:true)
                ??throw new InvalidDataException("Operation Hope maze missing");
            if(Match(source,@"^\[hidden boss maze\]").Success!=(i!=0)||!parsed.QuestConnections.IsEmpty
                ||parsed.Start.MapId!=550040||parsed.Rooms.Length!=23||parsed.BossX!=8||parsed.BossY!=1
                ||!parsed.Rooms.Any(r=>r.X==8&&r.Y==1&&r.MapId==550025))
                throw new InvalidDataException("Operation Hope maze identity changed");
            var clear=Numbers(Section(Block(source,"clear condition"),"clear map"));
            if(clear.Length<5||clear[0]!=clear.Length-2||clear[^1]!=1)
                throw new InvalidDataException("Operation Hope clear map list is malformed");
            var endings=clear[1..^1].Select(id=>checked((uint)id)).ToHashSet();
            var maze=BuildHopeRoute(parsed,areaMaps,warps,endings,readMap,(uint)rate[0],(uint)rate[1]);
            var hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(parsed.ResourceHash+world+info+counts)));
            result.Add(parsed with {Hope=maze,Warps=warps,EntryFatigueCost=0,RoomFatigueCost=0,
                DedicatedDropsOnly=true,SelectableDifficulties=[LocalOperationHope.Difficulty],ResourceHash=hash});
        }
        return result.MoveToImmutable();
    }

    private static void CheckHopeLimits(string counts)
    {
        // 一行的地城个数是可变的，不能把相邻次数组的限制当成 8523 的限制。
        var values=Numbers(Block(counts,"dungeon incount info"));
        int found=0;
        for(int i=0;i<values.Length;)
        {
            if(i+5>=values.Length||values[i+1]<=0||values[i+1]>values.Length-i-5)
                throw new InvalidDataException("Invalid dungeon incount group");
            int length=(int)values[i+1];
            if(values.AsSpan(i+2,length).Contains((long)LocalOperationHope.Dungeon))
            {
                if(length!=1||values[i]!=0||values[i+4]!=0)
                    throw new InvalidDataException("Operation Hope entry limits changed");
                // 日/周次数取 PVF 原值，改表即可生效（上限为原生 U8 上限 255）。
                LocalOperationHope.SetEntryLimits(values[i+3],values[i+5]);
                found++;
            }
            i+=length+5;
        }
        if(found!=1||!Numbers(Block(counts,"special weekly reset day")).Chunk(2).Any(pair=>pair is [LocalOperationHope.Dungeon,4]))
            throw new InvalidDataException("Missing Operation Hope Thursday reset");
    }

    private static LocalOperationHopeMaze BuildHopeRoute(LocalDungeonDefinition d,Dictionary<uint,HopeMap> maps,
        ImmutableArray<LocalDungeonWarp> warps,HashSet<uint> endings,Func<uint,string> readMap,uint hiddenRate,uint hiddenTotal)
    {
        // (8,1) 为保留标识，不能按普通地城的格子邻接或 Boss 坐标结算。
        var rooms=d.Rooms.Where(r=>r.MapId!=550025).ToArray();
        var cells=ImmutableDictionary.CreateBuilder<uint,LocalOperationHopeCell>();
        foreach(var room in rooms)
        {
            if(!maps.TryGetValue(room.MapId,out var meta))
                throw new InvalidDataException("Operation Hope map lacks an area");
            // 原生场景包按原始下标 i 生成，不筛掉后续触发波次，否则地图脚本会找不到对应出生位。
            var triggers=Numbers(Block(readMap(room.MapId),"monster create trigger"));
            bool end=endings.Contains(room.MapId);
            if(!triggers.Contains(-1L)||triggers.Length!=room.Monsters.Length||!room.Companions.IsEmpty
                ||room.Monsters.Any(m=>!m.BlocksRoom||m.Dummy||m.AiScriptIndex!=null||m.NativeSpawnIndex!=null)
                ||room.Monsters.Count(m=>m.Type==3)!=(end?1:0)||end!=(meta.Paid&&meta.Area>=6))
                throw new InvalidDataException("Operation Hope monster waves or end room changed: "+room.MapId);
            var exits=rooms.Where(target=>
            {
                var other=maps[target.MapId];
                if(!meta.Paid)return other.Paid&&meta.Area==other.Area
                    &&Math.Abs(room.X-target.X)+Math.Abs(room.Y-target.Y)==1;
                return !other.Paid&&meta.Next.Contains(other.Area)&&warps.Contains(new(room.X,room.Y,target.X,target.Y));
            }).Select(r=>r.MapId).ToImmutableArray();
            if(end!=exits.IsEmpty||meta.Paid&&exits.Length!=meta.Next.Length)
                throw new InvalidDataException("Unbound Operation Hope gate or terminal");
            cells.Add(room.MapId,new(meta.Area,meta.Mission,meta.Paid,end,exits));
        }
        var reached=new HashSet<uint>();
        void Walk(uint id,int depth)
        {
            var cell=cells[id];
            if(depth>7||cell.Paid!=(depth%2==1)||cell.Terminal!=(depth==7)||
                depth/2!=(cell.Area switch{0=>0,1 or 2=>1,3 or 4 or 5=>2,_=>3}))
                throw new InvalidDataException("Operation Hope must cross four areas in eight rooms");
            if(reached.Add(id))foreach(uint next in cell.Exits)Walk(next,depth+1);
        }
        Walk(d.Start.MapId,0);
        if(reached.Count!=22||cells.Values.Count(c=>c.Terminal)!=3)
            throw new InvalidDataException("Operation Hope maze has unreachable rooms or a missing terminal");
        return new(cells.ToImmutable(),hiddenRate,hiddenTotal);
    }
}
