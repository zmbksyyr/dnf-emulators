using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;
using PvfText=Serve100.Infrastructure.Resources.LocalGameplayResourceText;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    public LocalDungeonDefinition? SirocoDungeon(uint id,uint seed=0)=>Current().Siroco.GetValueOrDefault(id)?.Select(seed);

    private sealed record SirocoMaze(LocalDungeonDefinition Base,uint Boss,long[][] Positions)
    {
        public LocalDungeonDefinition Select(uint seed)
        {
            if(Positions.Length==0)return Base;
            // One authored row is an entrance/boss pair. Keep the same pair on room replays.
            var pair=Positions[seed%Positions.Length];
            var entrance=Base.Rooms.Single(r=>r.X==pair[0]&&r.Y==pair[1]);
            var target=Base.Rooms.Single(r=>r.X==pair[2]&&r.Y==pair[3]);
            var actor=new LocalDungeonMonster(Boss,Base.BasisLevel,3){NativeSpawnIndex=10000};
            var end=target with {Monsters=target.Monsters.Add(actor)};
            return Base with {Start=entrance,BossX=end.X,BossY=end.Y,Rooms=Base.Rooms.Replace(target,end)};
        }
    }

    // World 190 is private to the raid. Compile each mode as a unit so an
    // incomplete resource set can never consume a ticket for an unwinnable run.
    private ImmutableDictionary<uint,SirocoMaze> PrepareSiroco(ResourceIndex worlds,ResourceIndex dungeons,
        ResourceIndex maps,ResourceIndex monsters)
    {
        var result=ImmutableDictionary.CreateBuilder<uint,SirocoMaze>();
        foreach(var (single,hard) in new[]{(false,false),(true,false),(false,true)})
        {
            try
            {
                var config=resources.ReadText("etc/raid/siroco/siroco.etc",Budget);
                // [WEEKLY CLEAR COUNT]/[HARD WEEKLY CLEAR COUNT] 决定周通关次数（当前 2/1）。
                LocalSirocoRun.SetWeeklyLimits(Scalar(config,"WEEKLY CLEAR COUNT",-1),Scalar(config,"HARD WEEKLY CLEAR COUNT",-1));
                var world=resources.ReadText(worlds.Entries[LocalSirocoRun.Gate],Budget);
                var listed=Numbers(Block(world,"dungeon")).Chunk(2).Where(row=>row is [_, -1]).Select(row=>row[0]).ToHashSet();
                var phases=PvfText.Blocks(config,single?"SINGLE RAID PHASE":hard?"RAID PHASE OF HARDMODE":"PHASE");
                if(phases.Length!=2||Numbers(Section(config,"PHASE TIME OVER")) is not [2400,2400]
                    ||Numbers(Block(config,single?"SINGLE ENTRY COST":hard?"HARD ENTRY COST":"ENTRY COST")) is not [var ticket,1]
                    ||ticket!=new LocalSirocoRun(single,hard).Ticket)continue;
                var mode=new Dictionary<uint,SirocoMaze>();
                for(int phase=0;phase<2;phase++)
                {
                    var ids=PvfText.Blocks(phases[phase],"DUNGEON INFO").Select(row=>PvfText.Scalar(row,"INDEX",0)).ToHashSet();
                    int first=single?(phase==0?100000387:100000403):hard?(phase==0?100000343:100000359):(phase==0?100000231:100000261);
                    var expected=Enumerable.Range(first,phase==0?16:14).ToHashSet();
                    // 549、550 在困难第一阶段始终隐藏，不会开放。
                    if(hard&&phase==0){expected.Add(100000374);ids.ExceptWith([100000549,100000550]);}
                    if(!ids.SetEquals(expected))throw new InvalidDataException("Siroco phase list differs");
                    var rewards=ReadSirocoPool(phases[phase],phase,hard);
                    foreach(int number in ids)
                    {
                        uint id=(uint)number;
                        string text=resources.ReadText(dungeons.Entries[id],Budget);
                        if(!listed.Contains(id)||Scalar(text,"raid dungeon",0)!=1||!text.Contains("[no fatigue]",StringComparison.Ordinal))
                            throw new InvalidDataException("Invalid Siroco dungeon");
                        // Siroco uses a flat maze. Random rooms store an out-of-grid
                        // placeholder in [boss map], so parse the first valid pair first.
                        string maze=text.Replace("[size]","[maze info]\n[size]",StringComparison.Ordinal);
                        uint boss=0;
                        long[][] positions=[];
                        if(text.Contains("[random boss map]",StringComparison.Ordinal))
                        {
                            var table=Block(text,"random boss map");
                            positions=Numbers(Block(table,"coordinates")).Chunk(4).ToArray();
                            if(Numbers(Block(table,"boss index")) is not [var code]||!monsters.Entries.ContainsKey(code)
                                ||positions.Length==0||positions.Any(p=>p.Length!=4))
                                throw new InvalidDataException("Invalid Siroco boss placement");
                            boss=checked((uint)code);
                            var firstPair=positions[0];
                            maze=Grammar(@"^\[boss map\]\s*\d+\s+\d+").Replace(maze,$"[boss map]\n{firstPair[2]} {firstPair[3]}",1);
                        }
                        var map=ParseDefinition(id,maze,m=>resources.ReadDungeonMapText(maps.Entries[m],Budget),
                            code=>monsters.Entries.ContainsKey(code),0,mainline:true);
                        if(map is not {MinimumLevel:100,Difficulty:2,QuestConnections.IsEmpty:true}
                            ||boss==0&&!map.Rooms.Any(r=>r.X==map.BossX&&r.Y==map.BossY
                                &&r.Monsters.Any(m=>m is {Type:3,Dummy:false,BlocksRoom:true}))
                            ||positions.Any(p=>!map.Rooms.Any(r=>r.X==p[0]&&r.Y==p[1])
                                ||!map.Rooms.Any(r=>r.X==p[2]&&r.Y==p[3]&&r.Companions.IsEmpty)))
                            throw new InvalidDataException($"Invalid Siroco maze {id}");
                        var rooms=map.Rooms.Select(r=>r with {Monsters=r.Monsters.Select(m=>m.Dummy?m with {BlocksRoom=false}:m)
                            .ToImmutableArray()}).ToImmutableArray();
                        map=map with {Rooms=rooms,Start=rooms.Single(r=>r.X==map.Start.X&&r.Y==map.Start.Y),
                            EntryFatigueCost=0,RoomFatigueCost=0,DisableExperience=true,DisableDrops=true,
                            DisableClearReward=true,UsesOrdinaryRewards=false,ExperienceMultiplier=0,PartyLimit=1,
                            SirocoRewards=LocalSirocoRun.RewardMap(id)?new LocalRaidRewards(id,rewards.Hash,rewards.Boxes)
                                {TrophyPool=single||phase==0?null:Trophies.Pools[new LocalSirocoRun(single,hard).Ticket]}:null};
                        mode.Add(id,new(map,boss,positions));
                    }
                }
                result.AddRange(mode);
            }
            catch(Exception error) when(error is InvalidDataException or IOException or KeyNotFoundException
                or OverflowException or FormatException or RegexMatchTimeoutException)
            {
                // Keep other raid modes available if this PVF omits a dependency.
            }
        }
        return result.ToImmutable();
    }

    private (string Hash,ImmutableArray<LocalRaidRewards.Booster> Boxes) ReadSirocoPool(string phase,int index,bool hard)
    {
        string rules=PvfText.Section(phase,"CLEAR REWARD ITEM");
        const string prefix="`squad_item`";
        var rows=new List<(int Box,int Weight)>();
        foreach(string row in PvfText.Blocks(rules,"STATE REWARD").Where(r=>r.StartsWith(prefix,StringComparison.Ordinal)))
        {
            if(PvfText.Integers(row[prefix.Length..]) is not [-1,>0 and var weight,>0 and var box,0 or 1 or 2,0])
                throw new InvalidDataException("Invalid Siroco reward row");
            rows.Add((box,weight));
        }
        if(rows.Count!=(index==0?1:hard?14:13)||rows.Sum(b=>b.Weight)!=(index==0?100:10000))
            throw new InvalidDataException("Incomplete Siroco rewards");
        return ReadRaidBoosters(rules,rows,groupLimit:hard?4:3);
    }

    private (string Hash,ImmutableArray<LocalRaidRewards.Booster> Boxes) ReadRaidBoosters(
        string rules,IEnumerable<(int Box,int Weight)> rows,bool challenge=false,bool classic=false,int groupLimit=3)
    {
        var sources=new List<string>{rules};
        var templates=new Dictionary<uint,LocalItemTemplate>();
        var stacks=resources.ReadCommerceIndex("stackable").Entries;
        var gear=resources.ReadCommerceIndex("equipment").Entries;
        LocalItemTemplate Item(uint id)
        {
            if(templates.TryGetValue(id,out var item))return item;
            bool equipment=gear.ContainsKey(id);
            if(equipment==stacks.ContainsKey(id))throw new InvalidDataException($"Missing raid reward template {id}");
            string path=(equipment?gear:stacks)[id],hash=resources.Probe(path).Sha256;
            sources.Add(hash);
            return templates[id]=LocalPvfGiftItemTemplates.Parse(id,equipment,resources.ReadText(path,Budget),hash,
                equipment?resources.ReadWeaponRequirementTokens(path):null,lotteryCatalogSource:challenge&&id==10319561);
        }
        var boxes=ImmutableArray.CreateBuilder<LocalRaidRewards.Booster>();
        foreach(var (box,weight) in rows)
        {
            string path=stacks[box],text=resources.ReadText(path,Budget);
            sources.Add(resources.Probe(path).Sha256);
            var groups=ImmutableArray.CreateBuilder<ImmutableArray<LocalRaidRewards.Choice>>();
            foreach(string pool in PvfText.Blocks(PvfText.Section(text,"booster info"),"etc"))
            {
                var v=PvfText.Integers(pool);
                if(v.Length<4||v.Length%3!=1||v[0]!=1)throw new InvalidDataException($"Invalid raid item group {box}");
                var choices=ImmutableArray.CreateBuilder<LocalRaidRewards.Choice>();
                for(int i=1;i<v.Length;i+=3)
                {
                    if(v[i]<=0||v[i+1]<=0||v[i+2]<=0)throw new InvalidDataException($"Invalid raid item draw {box}");
                    choices.Add(new(Item((uint)v[i]),v[i+1],(uint)v[i+2]));
                }
                groups.Add(choices.ToImmutable());
            }
            if((challenge?groups.Count!=(box==10319568?1:2):groups.Count<(classic?1:2)||groups.Count>groupLimit)
                ||PvfText.Section(text,"stackable type")!="`[booster]` 0")
                throw new InvalidDataException($"Invalid raid booster {box}");
            boxes.Add(new((uint)box,weight,groups.ToImmutable(),text.Contains("[set epic exchange instance type]",StringComparison.Ordinal)));
        }
        itemTemplates?.RegisterGiftTemplates(templates.Values);
        return (Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",sources)))),boxes.ToImmutable());
    }
}
