using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private ImmutableDictionary<uint,LocalDungeonDefinition> PrepareNormalOzma(ResourceIndex worlds,ResourceIndex dungeons,
        ResourceIndex maps,ResourceIndex monsters)
    {
        // Keep CH.76 unavailable if any required map, stage reward or ticket contract is missing.
        try
        {
            var world=resources.ReadText(worlds.Entries[LocalOzmaGuide.Gate],Budget);
            var config=resources.ReadText("contents/2021/ozma_raid/etc/ozma.etc",Budget);
            // [WEEKLY CLEAR COUNT] 决定奥兹玛本周通关次数（当前 2），改表即可生效。
            LocalOzmaRun.SetWeeklyLimit(Scalar(config,"WEEKLY CLEAR COUNT",-1));
            if(Numbers(Block(config,"ENTRY COST")) is not [LocalOzmaGuide.Ticket,1])return ImmutableDictionary<uint,LocalDungeonDefinition>.Empty;
            var listed=Numbers(Block(world,"dungeon")).Chunk(2).Where(row=>row is [_, -1]).Select(row=>row[0]).ToHashSet();
            var result=ImmutableDictionary.CreateBuilder<uint,LocalDungeonDefinition>();
            for(uint id=100000592;id<=100000612;id++)
            {
                string text=resources.ReadText(dungeons.Entries[id],Budget);
                var map=ParseDefinition(id,text,m=>resources.ReadDungeonMapText(maps.Entries[m],Budget),code=>monsters.Entries.ContainsKey(code),0);
                uint boss=LocalOzmaRun.Boss(id);
                if(!listed.Contains(id)||map is not {MinimumLevel:100,Difficulty:4,DisableClearReward:true,QuestConnections.IsEmpty:true}
                    ||!text.Contains("[no fatigue]",StringComparison.Ordinal)
                    ||boss!=0&&!map.Rooms.Any(r=>r.X==map.BossX&&r.Y==map.BossY&&r.Monsters.Any(m=>m is {Dummy:false,Type:3}&&m.Code==boss)))
                    return ImmutableDictionary<uint,LocalDungeonDefinition>.Empty;
                // The three junctions use dummy bosses as exit markers. Throne
                // pattern controllers also don't participate in the hunt-boss condition.
                var rooms=map.Rooms.Select(room=>room with {Monsters=room.Monsters.Select(m=>
                    m.Dummy||LocalOzmaRun.IsThrone(id)&&room.X==map.BossX&&room.Y==map.BossY&&m.Code!=boss
                        ?m with {BlocksRoom=false}:m).ToImmutableArray()}).ToImmutableArray();
                var warps=Matches(Block(text,"warp map condition",optional:true),
                    @"^\[source grid pos\]\s+(\d+)\s+(\d+)\s+\[dest grid pos\]\s+(\d+)\s+(\d+)")
                    .Select(m=>new LocalDungeonWarp(Width(Number(m.Groups[1].Value)),Width(Number(m.Groups[2].Value)),
                        Width(Number(m.Groups[3].Value)),Width(Number(m.Groups[4].Value)))).Distinct().ToImmutableArray();
                result.Add(id,map with {Rooms=rooms,Start=rooms.Single(r=>r.X==map.Start.X&&r.Y==map.Start.Y),Warps=warps,
                    EntryFatigueCost=0,RoomFatigueCost=0,DisableExperience=true,DisableDrops=true,UsesOrdinaryRewards=false,
                    ExperienceMultiplier=0,OzmaRewards=LocalOzmaRun.StageReward(id)?PrepareOzmaRewards(map):null});
            }
            return result.ToImmutable();
        }
        catch(Exception error) when(error is InvalidDataException or IOException or KeyNotFoundException
            or OverflowException or FormatException or RegexMatchTimeoutException)
        {
            return ImmutableDictionary<uint,LocalDungeonDefinition>.Empty;
        }
    }

    // World 196 also lists the regular and squad variants. Only the five guide mazes
    // belong to this catalog. The resource hash covers the DGN and its selected MAPs.
    private static readonly (uint Id,uint Boss,string Hash)[] OzmaGuides=[
        (LocalOzmaGuide.Entrance,109012547,"7F31E4151561896F6611EC86457BDB2FE8BC4E8267E9F22E179E25DB6A4E4786"),
        (400001552,109012541,"FF3387E91DC0B4F5202B6DB96E0A62116BE9AA11EDB4C697CE18AA42114433F2"),
        (400001553,109012554,"AFFAEC5575B3FF4CD915754374F98FEA6C4ABCCD0707FAC299AFFEF4C9AD7745"),
        (400001554,109012561,"B5D88E90331B37A563B41F72E2F06689780812529AAA1DDB06336D8D4A4B7391"),
        (400001555,109010898,"0568AA5C489B7005A53FF6F1B8753D1588D9CCFE1561307471EDB083D66C75D9")];

    internal static ImmutableDictionary<uint,LocalDungeonDefinition> PrepareOzmaGuides(Func<string> readWorld,Func<uint,string> readDungeon,
        Func<uint,string> readMap,Func<uint,bool> knownMonster,Func<LocalDungeonDefinition,LocalOzmaRewards>? rewards=null)
    {
        var result=ImmutableDictionary.CreateBuilder<uint,LocalDungeonDefinition>();
        long[] world;
        try{world=Numbers(Block(readWorld(),"dungeon"));}
        catch(Exception error) when(Unavailable(error)){return result.ToImmutable();}
        var listed=world.Chunk(2).Where(pair=>pair is [_, -1]).Select(pair=>pair[0]).ToHashSet();
        foreach(var (id,boss,hash) in OzmaGuides)
        {
            if(!listed.Contains(id))continue;
            try
            {
                var parsed=ParseDefinition(id,readDungeon(id),readMap,knownMonster,0);
                // The throne contains an earlier dummy with the same code as its final boss.
                if(parsed is not {MinimumLevel:100,Difficulty:0,QuestConnections.IsEmpty:true,DisableClearReward:true}
                    ||!Serve100.Game.ResourcePins.Matches(parsed.ResourceHash,hash,"ozma-guide#"+id)||!parsed.Rooms.Any(room=>room.X==parsed.BossX&&room.Y==parsed.BossY
                        &&room.Monsters.Any(m=>m.Code==boss&&m is {Type:3,Dummy:false,BlocksRoom:true})))continue;
                // Elinos lacks [disable drop item]. Guide maps still have no ordinary reward owner.
                result.Add(id,parsed with {EntryFatigueCost=0,RoomFatigueCost=0,DisableExperience=true,
                    DisableDrops=true,UsesOrdinaryRewards=false,ExperienceMultiplier=0});
                // Preserve the verified map if a separate reward dependency fails. The stage
                // owner requires a complete plan before allowing a reward-bearing clear.
                if(id is 400001552 or 400001555&&rewards is not null)
                    result[id]=result[id] with {OzmaRewards=rewards(result[id])};
            }
            catch(Exception error) when(Unavailable(error))
            {
                // A missing optional map must not suppress the entrance or the other guide routes.
                continue;
            }
        }
        return result.ToImmutable();

        static bool Unavailable(Exception error)=>error is InvalidDataException or IOException or KeyNotFoundException
            or OverflowException or FormatException or RegexMatchTimeoutException;
    }
}
