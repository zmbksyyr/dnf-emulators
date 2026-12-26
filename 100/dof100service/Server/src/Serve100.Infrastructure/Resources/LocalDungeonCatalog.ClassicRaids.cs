using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    // 普雷和漩涡的引导图不在普通 WDM 选图表中，由攻坚进度决定可进入的 DGN。
    // 漩涡同一 DGN 有多套迷宫，按战局分配的序号选整套，保留原生 MazeIndex。
    public LocalDungeonDefinition? ClassicRaidDungeon(uint id,uint seed=0)
        =>Current().ClassicRaids.TryGetValue(id,out var variants)?variants[(int)(seed%(uint)variants.Length)]:null;

    private ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>> PrepareClassicRaids(
        ResourceIndex dungeons,ResourceIndex maps,ResourceIndex monsters,LocalMonsterObjectTypes objectTypes)
    {
        var result=ImmutableDictionary.CreateBuilder<uint,ImmutableArray<LocalDungeonDefinition>>();
        AddMode(Enumerable.Range(5350,9),1);
        AddMode(Enumerable.Range(291100382,16).Except([291100383]),1);
        AddMode(Enumerable.Range(291100339,26),4);
        AddMode(Enumerable.Range(4988,16).Except([5000]),4);
        return result.ToImmutable();

        void AddMode(IEnumerable<int> ids,byte limit)
        {
            // 缺图的路线不能开战扣票，其余三个模式独立。
            try
            {
                var mode=ids.ToDictionary(id=>(uint)id,id=>ReadMazes((uint)id,limit));
                result.AddRange(mode);
            }
            catch(Exception error) when(error is InvalidDataException or IOException or KeyNotFoundException
                or OverflowException or FormatException or RegexMatchTimeoutException)
            {
                return;
            }
        }

        ImmutableArray<LocalDungeonDefinition> ReadMazes(uint id,byte limit)
        {
            var text=resources.ReadText(dungeons.Entries[id],Budget);
            int count=Matches(text,@"^\[maze info\]").Count();
            if(count==0||Scalar(text,"raid dungeon",0)!=1||Scalar(text,"difficulty",-1)!=2
                ||!Match(text,@"^\[no fatigue\]").Success)
                throw new InvalidDataException($"Missing classic raid entry rules for {id}");
            var warps=Matches(Block(text,"warp map condition",optional:true),
                @"^\[source grid pos\]\s+(\d+)\s+(\d+)\s+\[dest grid pos\]\s+(\d+)\s+(\d+)")
                .Select(m=>new LocalDungeonWarp(Width(Number(m.Groups[1].Value)),Width(Number(m.Groups[2].Value)),
                    Width(Number(m.Groups[3].Value)),Width(Number(m.Groups[4].Value)))).ToImmutableArray();
            var variants=ImmutableArray.CreateBuilder<LocalDungeonDefinition>(count);
            for(int i=0;i<count;i++)
            {
                var maze=ParseDefinition(id,text,map=>resources.ReadDungeonMapText(maps.Entries[map],Budget),
                    code=>monsters.Entries.ContainsKey(code),i,mainline:true,objectTypes:objectTypes.Lookup);
                if(maze is not {MinimumLevel:95,Difficulty:0,QuestConnections.IsEmpty:true}
                    ||!maze.Rooms.Any(room=>maze.IsBossRoom(room)&&room.Monsters.Any(m=>m is {Type:3,Dummy:false,BlocksRoom:true}))
                    ||warps.Any(w=>!maze.Rooms.Any(r=>r.X==w.SourceX&&r.Y==w.SourceY)
                        ||!maze.Rooms.Any(r=>r.X==w.DestinationX&&r.Y==w.DestinationY)))
                    throw new InvalidDataException($"Invalid classic raid maze {id}/{i}");
                LocalMainlineDungeonCatalog.RequireReachable(maze);
                variants.Add(maze with
                {
                    Warps=warps,PartyLimit=limit,SelectableDifficulties=[0,2],EntryFatigueCost=0,RoomFatigueCost=0,
                    DisableExperience=true,DisableDrops=true,DisableClearReward=true,ExperienceMultiplier=0,
                    UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false
                });
            }
            return variants.MoveToImmutable();
        }
    }
}
