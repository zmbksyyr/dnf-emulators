using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    // The event has no unconditional ordinary route. A host must explicitly enable 2514.
    public bool Event2514Enabled {get;init;}
    public Func<ushort,uint,bool>? GuildDungeonUnlocked {get;init;}
    public Func<ushort,uint>? GuildOf {get;init;}
    private bool CountedAllowed(int gate,uint id,LocalCharacter actor)=>LocalCountedDungeon.Eligible(gate,id,actor,Event2514Enabled)
        &&(!LocalCountedDungeon.Guild(id)||GuildDungeonUnlocked?.Invoke(actor.Id,id)==true);

    private ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>> BuildCounted(ResourceIndex worlds,ResourceIndex dungeons,
        ResourceIndex maps,ResourceIndex monsters,ResourceIndex aics,LocalMonsterObjectTypes objectTypes)
    {
        var result=ImmutableDictionary.CreateBuilder<uint,ImmutableArray<LocalDungeonDefinition>>();
        var limits=resources.ReadText("etc/dungeonetc/dungeonincountinfo.etc",Budget);
        foreach(int gate in new[]{49,193,114,37})
        {
            if(!worlds.Entries.TryGetValue(gate,out var path))continue;
            var entries=ParseSkySelector(resources.ReadText(path,Budget));
            foreach(var entry in entries)
            {
                uint id=entry.Dungeon;
                if(entry.InProgress||!((gate==49&&id==LocalCountedDungeon.Disaster&&entry.Quest==6146)
                    ||gate==193&&id==LocalCountedDungeon.Revelation||gate==114&&id==LocalCountedDungeon.WeeklyRift
                    ||gate==37&&LocalCountedDungeon.Guild(id)))continue;
                if(!dungeons.Entries.TryGetValue(id,out var dgn))continue;
                string source=resources.ReadText(dgn,Budget);
                var pool=ImmutableArray.CreateBuilder<LocalDungeonDefinition>();
                var rewards=ImmutableArray<(LocalItemTemplate Box,int Weight)>.Empty;
                if(id==LocalCountedDungeon.Revelation)
                {
                    if(!source.Contains("`the night of revelation`",StringComparison.Ordinal)
                        ||!limits.Contains("1 100000548 2 0 -1 0",StringComparison.Ordinal)
                        ||!limits.Contains("1 100000548 6 0",StringComparison.Ordinal))continue;
                    var account=LocalDungeonSpecialRewardNativeSource.Parse(resources.ReadText("etc/dungeonspecialreward.etc",Budget))
                        .AccountRewards.Single(r=>r.AccountDungeon==id);
                    if(account is not {Limit:6,Cycle:1}||account.Rewards.Any(r=>r is not {Kind:0,Difficulty:1,Count:1,Weight:>0})
                        ||account.Rewards.Sum(r=>(long)r.Weight)!=10000)continue;
                    var items=resources.ReadCommerceIndex("stackable").Entries;
                    rewards=account.Rewards.Select(row=>{
                        string file=items[row.Item];
                        return (LocalPvfGiftItemTemplates.Parse(row.Item,false,resources.ReadText(file,Budget),resources.Probe(file).Sha256),checked((int)row.Weight));
                    }).ToImmutableArray();
                }
                if(id==LocalCountedDungeon.WeeklyRift&&(!limits.Contains("400000096 2514",StringComparison.Ordinal)
                    ||!limits.Contains("1 400000096 3 0",StringComparison.Ordinal)||Scalar(source,"event dungeon chn",-1)!=1))continue;
                if(gate==37&&(Scalar(source,"guild dungeon",0)!=1
                    ||!limits.Contains("6 8500 8503 8504 8505 8507 8508 3 0 6 0",StringComparison.Ordinal)))continue;
                long[] targets=id==LocalCountedDungeon.Disaster?Numbers(Block(source,"enter random dungeon list")):[id];
                if(id==LocalCountedDungeon.Disaster&&(targets is not [5341,5342,5343,5344,5345]
                    ||!targets.All(n=>entries.Any(r=>r.Dungeon==n&&r.Quest==6146)&&limits.Contains($"1 {n} 10 0",StringComparison.Ordinal))))continue;
                foreach(long target in targets)
                {
                    string text=resources.ReadText(dungeons.Entries[target],Budget);
                    if(gate==49&&(!text.Contains("`disaster dungeon`",StringComparison.Ordinal)
                        ||Scalar(text,"shared difficult dungeon index",-1)!=id))continue;
                    var warps=Matches(Block(text,"warp map condition",optional:true),
                        @"^\[source grid pos\]\s+(\d+)\s+(\d+)\s+\[dest grid pos\]\s+(\d+)\s+(\d+)")
                        .Select(m=>new LocalDungeonWarp(Width(Number(m.Groups[1].Value)),Width(Number(m.Groups[2].Value)),
                            Width(Number(m.Groups[3].Value)),Width(Number(m.Groups[4].Value)))).ToImmutableArray();
                    int count=Matches(text,@"^\[maze info\]").Count();
                    for(int maze=0;maze<count;maze++)
                    {
                        var map=ParseDefinition(checked((uint)target),text,m=>resources.ReadDungeonMapText(maps.Entries[m],Budget),
                            code=>monsters.Entries.ContainsKey(code),maze,true,code=>aics.Entries.ContainsKey(code),objectTypes.Lookup);
                        if(map is null||!map.QuestConnections.IsEmpty)continue;
                        if(id==8503)
                        {
                            // This tower removes itself on load because 56042 is absent from 33933.
                            map=map with {Rooms=[..map.Rooms.Select(r=>r.MapId!=33933?r:r with
                                {Monsters=[..r.Monsters.Select(m=>m.Code==63758?m with {BlocksRoom=false}:m)]})]};
                        }
                        bool free=Match(text,@"^\[no fatigue\]").Success;
                        // 5340 owns the designated difficulty. Prepare the selected children's drop
                        // tables with this difficulty before allowing a lower slot at C16.
                        pool.Add(map with {Difficulty=gate==49?Width(Scalar(source,"designate dungeon difficulty",2)):map.Difficulty,
                            EntryFatigueCost=free?(ushort)0:map.EntryFatigueCost,RoomFatigueCost=free?(ushort)0:map.RoomFatigueCost,
                            DisableExperience=map.DisableExperience||Match(text,@"^\[no experience monster and result\]").Success,
                            UsesOrdinaryRewards=false,RevelationRewards=rewards,Warps=warps,
                            PartyLimit=Width(Scalar(text,"limit party count",4)),SelectableDifficulties=gate==49?map.SelectableDifficulties:[map.Difficulty]});
                    }
                }
                if(pool.Count==(gate switch {49=>10,114=>9,37 when id==8500=>3,_=>1}))result[id]=pool.ToImmutable();
            }
        }
        return result.ToImmutable();
    }
}
