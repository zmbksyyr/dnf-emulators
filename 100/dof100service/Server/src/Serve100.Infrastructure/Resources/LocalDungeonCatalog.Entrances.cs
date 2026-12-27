using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    public sealed record EntranceStatus(int Gate,uint Dungeon,string Status,string Detail);
    public sealed record EntranceSummary(int Worlds,int TownGates,int Selectors,int Added,int Mazes,
        ImmutableArray<EntranceStatus> Entries);
    public EntranceSummary EntranceReport=>Current().Entrances.Report;

    private sealed record OrdinaryEntrance(uint Id,ImmutableArray<int> Unlocks,
        ImmutableArray<(LocalDungeonDefinition Dungeon,int Weight)> Variants)
    {
        public byte MinimumLevel=>Variants[0].Dungeon.MinimumLevel;
        public bool Allowed(LocalCharacter character)=>character.Gameplay.Initialized
            &&Unlocks.Any(quest=>quest==-1||character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)quest)!=0);
    }

    // Keep permission on (gate, dungeon). Only the immutable maze pool is shared across gates.
    private sealed record EntranceDirectory(ImmutableDictionary<int,ImmutableDictionary<uint,OrdinaryEntrance>> Gates,
        ImmutableArray<LocalDungeonDefinition> Definitions,EntranceSummary Report)
    {
        public static EntranceDirectory Empty {get;}=new(ImmutableDictionary<int,ImmutableDictionary<uint,OrdinaryEntrance>>.Empty,
            [],new(0,0,0,0,0,[]));
        public OrdinaryEntrance? Find(int gate,uint id)=>Gates.GetValueOrDefault(gate)?.GetValueOrDefault(id);
    }

    private EntranceDirectory DiscoverEntrances(Snapshot prepared,ResourceIndex worlds,ResourceIndex dungeons,
        ResourceIndex maps,ResourceIndex monsters,ResourceIndex aics,LocalMonsterObjectTypes objectTypes,HashSet<uint> reserved)
    {
        var townGates=(towns??new LocalTownRoutes(resources)).DungeonGates;
        var existing=Definitions(prepared).Select(d=>d.Id).Concat(prepared.Ozma.Keys).ToHashSet();
        var gates=ImmutableDictionary.CreateBuilder<int,ImmutableDictionary<uint,OrdinaryEntrance>>();
        var pools=new Dictionary<uint,ImmutableArray<(LocalDungeonDefinition Dungeon,int Weight)>>();
        var report=ImmutableArray.CreateBuilder<EntranceStatus>();
        int selectors=0;
        string assaultInfo=resources.ReadText("etc/dungeonetc/assaultmodedungeoninfo.etc",Budget);
        var assault=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(
            assaultInfo,"exclude display dungeon")).ToHashSet();
        var tickets=new RiftTickets(resources.ReadText("etc/freepassitem.etc",Budget),resources.ReadText("etc/detectionstone.etc",Budget));
        LocalDungeonDefinition ReadAssault(uint id)=>ParseRift(49,id,resources.ReadText(dungeons.Entries[id],Budget),tickets,
            map=>resources.ReadDungeonMapText(maps.Entries[map],Budget),code=>monsters.Entries.ContainsKey(code),
            code=>aics.Entries.ContainsKey(code),objectTypes.Lookup).Single().Dungeon;
        foreach(var (key,path) in worlds.Entries.OrderBy(r=>r.Key))
        {
            int gate=checked((int)key);
            string world=resources.ReadText(path,Budget);
            if(Match(world,@"^\[dungeon\]\s*^\[/dungeon\]").Success)
            {
                report.Add(new(gate,0,"Empty",path));
                continue;
            }
            ImmutableArray<SelectorRow> rows;
            try{rows=ParseSkySelector(world);}
            catch(InvalidDataException e){report.Add(new(gate,0,"SelectorError",e.Message));continue;}
            selectors+=rows.Length;
            var entries=ImmutableDictionary.CreateBuilder<uint,OrdinaryEntrance>();
            foreach(var group in rows.GroupBy(row=>row.Dungeon))
            {
                uint id=group.Key;
                void Note(string status,string detail)=>report.Add(new(gate,id,status,detail));
                if(!dungeons.Entries.TryGetValue(id,out var dungeonPath)){Note("MissingDungeon",path);continue;}
                if(existing.Contains(id)){Note("PreparedId",dungeonPath);continue;}
                if(!townGates.Contains(gate)){Note("NoOrdinaryTownGate",path);continue;}
                var unlocks=group.Where(row=>!row.InProgress).Select(row=>row.Quest).Distinct().ToImmutableArray();
                if(unlocks.IsEmpty){Note("QuestOnly",dungeonPath);continue;}
                if(gate==49&&assault.Contains((int)id))
                {
                    // World49 contains display slots only. Admit actual missions associated with those slots.
                    foreach(var mission in Numbers(Block(assaultInfo,"mission info list")).Chunk(3).Where(r=>r is [_,>0,0]&&r[0]==id))
                    {
                        uint missionId=checked((uint)mission[1]);
                        try
                        {
                            var d=ReadAssault(missionId);
                            pools.Add(missionId,[(d,1)]);
                            entries.Add(missionId,new(missionId,unlocks,pools[missionId]));
                            report.Add(new(gate,missionId,"Registered",$"assault slot={id}"));
                        }
                        catch(InvalidDataException e){report.Add(new(gate,missionId,"NotOrdinary",e.Message));}
                    }
                    Note("Dedicated",dungeonPath);continue;
                }
                if(reserved.Contains(id)){Note("Dedicated",dungeonPath);continue;}
                try
                {
                    if(!pools.TryGetValue(id,out var variants))
                    {
                        string source=resources.ReadText(dungeonPath,Budget);
                        variants=id is 316 or 7191||IsTimeRift(id)||IsTayberrs(id)
                            ?ParseRift(gate,id,source,tickets,map=>resources.ReadDungeonMapText(maps.Entries[map],Budget),
                                code=>monsters.Entries.ContainsKey(code),code=>aics.Entries.ContainsKey(code),objectTypes.Lookup)
                            :ParseDiscoveredVariants(id,source,
                            map=>resources.ReadDungeonMapText(maps.Entries[map],Budget),
                            code=>monsters.Entries.ContainsKey(code),code=>aics.Entries.ContainsKey(code),objectTypes.Lookup);
                        if(gate==49&&id==530)
                        {
                            // The daily retry ticket is filed under group 70, the ordinary Dawn passes under 72.
                            var daybreak=resources.ReadText("etc/crackofdaybreak.etc",Budget);
                            if(Numbers(Block(daybreak,"dungeon list")) is not [530])
                                throw new InvalidDataException("Unexpected Daybreak counter owner");
                            var dawn=tickets.ForGate(49,70,72) with {DailyLimit=Width(Scalar(daybreak,"daily enter count",0))};
                            if(dawn.DailyLimit==0)throw new InvalidDataException("Invalid Daybreak daily entry limit");
                            variants=variants.Select(row=>(row.Dungeon with {EntryOptions=dawn},row.Weight)).ToImmutableArray();
                        }
                        if(id==316)
                        {
                            long limit=Scalar(resources.ReadText("etc/particularhellparty.etc",Budget),"daily open chance",0);
                            if(limit is <1 or >255)throw new InvalidDataException("Invalid Pandemonium Rift daily limit");
                            variants=variants.Select(row=>(row.Dungeon with
                                {EntryOptions=row.Dungeon.EntryOptions! with {DailyLimit=(byte)limit}},row.Weight)).ToImmutableArray();
                        }
                        pools.Add(id,variants);
                    }
                    entries.Add(id,new(id,unlocks,variants));
                    Note("Registered",$"{dungeonPath} | quests={string.Join(',',unlocks)} | mazes={variants.Length}");
                }
                catch(InvalidDataException e){Note("NotOrdinary",e.Message);}
            }
            if(entries.Count!=0)gates.Add(gate,entries.ToImmutable());
        }
        var definitions=pools.Values.SelectMany(rows=>rows.Select(row=>row.Dungeon)).ToImmutableArray();
        return new(gates.ToImmutable(),definitions,new(worlds.Entries.Count,townGates.Count,selectors,
            gates.Values.Sum(g=>g.Count),definitions.Length,report.ToImmutable()));
    }
}
