using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class LegacyRaidDungeonTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Classic raids Prey landing uses the arrived stop, wing and boarding deadline",PreyLanding);
        yield return ("Luke and Anton fixed entrances preserve unranked actors, boss, tickets and fatigue",Parse);
        yield return ("Siroco challenge daily attempts and weekly account roster",SirocoLimits);
        yield return ("Normal Fiend clear grants once after rollback, with weekly song limits",LocalDungeonSettlementTests.NormalFiendClear);
    }
    private static Task PreyLanding()
    {
        var guide=new LocalClassicRaidRun(true,true);
        Check.Equal(0u,LocalRaidModule.PreyGuideTarget(guide,4,0,4));
        Check.Equal(291100391u,LocalRaidModule.PreyGuideTarget(guide,4,1,5));
        Check.Equal(291100390u,LocalRaidModule.PreyGuideTarget(guide with {Branch=1},4,1,5));
        Check.Equal(0u,LocalRaidModule.PreyGuideTarget(guide,4,5,5));
        Check.Equal(0u,LocalRaidModule.PreyGuideTarget(guide,5,1,5));
        Check.Equal(291100382u,LocalRaidModule.PreyGuideTarget(guide,5,9,10));
        Check.Equal(0u,LocalRaidModule.PreyGuideTarget(guide,4,1,10));
        Check.Equal(0u,LocalRaidModule.PreyGuideTarget(guide,4,1,20));
        var sky=guide with {Cleared=[291100391,291100393],PhaseStarted=40};
        Check.Equal(0u,LocalRaidModule.PreyGuideTarget(sky,4,40,70));
        Check.Equal(291100396u,LocalRaidModule.PreyGuideTarget(sky,4,79,80));
        Check.Equal(0u,LocalRaidModule.PreyGuideTarget(sky,5,80,90));
        Check.Equal(291100394u,LocalRaidModule.PreyGuideTarget(sky,4,95,100));
        var nest=sky with {Cleared=[..sky.Cleared,291100394]};
        Check.Equal(291100397u,LocalRaidModule.PreyGuideTarget(nest,5,105,110));
        Check.Equal(0u,LocalRaidModule.PreyGuideTarget(nest,4,105,110));
        return Task.CompletedTask;
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Aeterna PVF real field battle, settlement and recovery",LocalDungeonSettlementTests.AeternaBattle);
        yield return ("Dark Dimension PVF gates, 239 mazes, trace and courtyard linked clears",LocalDungeonSettlementTests.DarkDimensionPvF);
        yield return ("Actual Luke and Anton ordinary selectors admit 27 reachable resource mazes and Siroco challenge clears nine stages",Actual);
        yield return ("Classic raids PVF all Fiendwar and Prey mazes reach their native bosses",ClassicRaids);
    }
    private static Task ClassicRaids()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        ILocalDungeonCatalog catalog=new LocalDungeonCatalog(resources);
        int count=0,rooms=0,bosses=0,warps=0;
        var ids=Enumerable.Range(5350,9).Concat(Enumerable.Range(291100339,26))
            .Concat(Enumerable.Range(4988,16)).Concat(Enumerable.Range(291100382,16))
            .Select(id=>(uint)id).Where(LocalClassicRaidRun.IsMap).ToArray();
        Check.Equal(65,ids.Length);
        foreach(uint id in ids)
        {
            bool guide=id is >=5350 and <=5358 or >=291100382;
            for(uint seed=0;seed<=6;seed++)
            {
                var maze=catalog.ClassicRaidDungeon(id,seed)??throw new InvalidDataException($"Missing raid maze {id}/{seed}");
                if(seed!=0&&maze.MazeIndex==0)break;
                Check.True(maze.Id==id&&maze.MazeIndex==seed&&maze.PartyLimit==(guide?1:4));
                Check.True(maze is {MinimumLevel:95,EntryFatigueCost:0,RoomFatigueCost:0,DisableExperience:true,
                    DisableDrops:true,DisableClearReward:true,UsesOrdinaryRewards:false,ResourceHash.Length:64});
                Check.True(maze.SelectEnterDifficulty(0,0)!=null&&maze.SelectEnterDifficulty(0,2)!=null
                    &&maze.SelectEnterDifficulty(0,1)==null);
                var state=LocalDungeonState.Empty with {Definition=maze,Room=maze.Start};
                foreach(var next in LocalDungeonNavigation.OrderedRooms(maze).Skip(1))
                {
                    var current=state.Room!;
                    if(current.Monsters.Any(m=>m.BlocksRoom))
                        Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.Destination(state,next.X,next.Y));
                    state=state with {ClearedRooms=state.ClearedRooms.Add((current.X,current.Y))};
                    var destination=LocalDungeonNavigation.Destination(state,next.X,next.Y);
                    Check.True(destination==next&&destination.MapId!=0);
                    state=state with {Room=destination};
                }
                Check.True(maze.IsBossRoom(state.Room!));
                int targets=state.Room!.Monsters.Count(m=>m is {Type:3,Dummy:false,BlocksRoom:true,Code:>0});
                Check.True(targets>0);
                count++;rooms+=maze.Rooms.Length;bosses+=targets;warps+=maze.Warps.Length;
            }
        }
        Check.Equal((166,485,169,12),(count,rooms,bosses,warps));
        Check.True(catalog.ClassicRaidDungeon(5350,0)?.Start.MapId==292105625
            &&catalog.ClassicRaidDungeon(5350,1)?.Start.MapId==59945);
        foreach(uint other in new uint[]{5000,5346,291100383,400000016,400000032})
            Check.True(catalog.ClassicRaidDungeon(other) is null);
        return Task.CompletedTask;
    }
    private static Task SirocoLimits()
    {
        var now=new DateTimeOffset(2026,12,18,12,0,0,TimeSpan.FromHours(8));
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,1,[]);
        var own=new LocalAbaddonHistory(1,"one",assets.Receipts);
        var (attempt,cost)=LocalSirocoChallenge.Plan(assets,[own],LocalSirocoChallenge.First,Guid.NewGuid(),now);
        Check.Equal((ushort)30,cost);
        var first=assets with {Receipts=assets.Receipts.Add(attempt.Key,new(attempt.Key,attempt.Id.ToString("N"),"admitted"))};
        Check.Equal((ushort)0,LocalSirocoChallenge.Plan(first,[],LocalSirocoChallenge.First,Guid.NewGuid(),now).Cost);
        var peer=own with {Character=2,Receipts=first.Receipts};
        Check.Throws<InvalidDataException>(()=>LocalSirocoChallenge.Plan(assets,[own,peer,peer with {Character=3},peer with {Character=4}],
            LocalSirocoChallenge.First,Guid.NewGuid(),now));
        var second=LocalSirocoChallenge.Plan(first,[own],LocalSirocoChallenge.First,Guid.NewGuid(),now.AddDays(1)).Attempt;
        var both=first with {Receipts=first.Receipts.Add(second.Key,new(second.Key,second.Id.ToString("N"),"admitted"))};
        Check.Throws<InvalidDataException>(()=>LocalSirocoChallenge.Plan(both,[own],LocalSirocoChallenge.First,Guid.NewGuid(),now.AddDays(2)));
        Check.Equal((ushort)30,LocalSirocoChallenge.Plan(both,[own],LocalSirocoChallenge.First,Guid.NewGuid(),now.AddDays(7)).Cost);
        return Task.CompletedTask;
    }
    private static Task Parse()
    {
        const string luke="""
            [minimum required level]
            90
            [basis level]
            120
            [maze info]
            [size]
            2 1
            [greed]
            `BBEE`
            [map specification]
            `map` 0 0 74113 `boss` 1 0 74106
            [/map specification]
            [start map]
            0 0
            [/start map]
            [boss map]
            1 0
            [/boss map]
            [designate dungeon difficulty]
            2
            [use fatigue only start dungeon]
            8
            [/use fatigue only start dungeon]
            [required item]
            10099829 5 1
            [/required item]
            [raid normal dungeon]
            [normal luke dungeon]
            """;
        const string first="[monster]\n56700 1 0 673 385 0 1 1 `[fixed]`\n[/monster]\n";
        const string last="[monster]\n56673 1 0 787 331 0 1 1 `[fixed]` `[boss]`\n[/monster]\n";
        LocalDungeonDefinition Read(string text,string start=first,uint id=100000153)
            =>LocalDungeonCatalog.ParseLegacyRaid(id,text,map=>map==74113?start:last,_=>true,_=>false);
        var entrance=Read(luke);
        Check.True(entrance is {Difficulty:2,EntryFatigueCost:8,RoomFatigueCost:0,EntryMaterialId:10099829,
            EntryMaterialCount:5,EntryTicketCount:0,AllowsOrdinaryMonsterDrops:true,UsesOrdinaryRewards:false});
        Check.True(entrance.Start.Monsters.Single() is {Code:56700,Type:0,Level:120,BlocksRoom:true});
        Check.True(entrance.SelectDifficulty(0) is null&&entrance.SelectDifficulty(2)==entrance);
        Check.Throws<InvalidDataException>(()=>Read(luke.Replace("10099829 5 1","10099829 0 1",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Read(luke,first.Replace("56700","56701",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Read(luke,id:100000155));
        Check.Throws<InvalidDataException>(()=>Read(luke,id:9595));
        var anton=luke.Replace("90","85",StringComparison.Ordinal).Replace("120","115",StringComparison.Ordinal)
            .Replace("10099829 5 1","3341 8 1",StringComparison.Ordinal).Replace("normal luke","anton",StringComparison.Ordinal)
            .Replace("8\n[/use","4\n[/use",StringComparison.Ordinal).Replace("8\r\n[/use","4\r\n[/use",StringComparison.Ordinal);
        Check.True(Read(anton,last,9595) is {MinimumLevel:85,EntryFatigueCost:4,RoomFatigueCost:0,
            EntryMaterialId:3341,EntryMaterialCount:8,Difficulty:2});
        return Task.CompletedTask;
    }
    private static void CheckDiscovery(LocalDungeonCatalog catalog,LocalCharacter player)
    {
        var report=catalog.EntranceReport;
        var all=catalog.PreparedDefinitions().Where(d=>d.DiscoveredOrdinary).ToArray();
        Check.True(report.Worlds>=210&&report.Added>=11&&all.Length==report.Mazes);
        Check.True(report.Entries.All(row=>row.Status!="SelectorError"));
        var unlocked=player with {Gameplay=player.Gameplay with {Quests=player.Gameplay.Quests with
            {Cleared=player.Gameplay.Quests.Cleared.SetItem(3167,1).SetItem(6082,1).SetItem(12392,1)
                .SetItem(6116,1).SetItem(2888,1).SetItem(5783,1).SetItem(10104,1).SetItem(10106,1)
                .SetItem(10108,1).SetItem(10110,1).SetItem(10112,1)}}};
        foreach(var row in report.Entries.Where(row=>row.Status=="Registered"))
        {
            var variants=all.Where(d=>d.Id==row.Dungeon).ToArray();
            var def=variants.First();
            Check.True(catalog.AvailableForCharacter(row.Gate,unlocked).Contains(row.Dungeon));
            Check.True(!catalog.AvailableForCharacter(row.Gate,unlocked with {Level=(byte)(def.MinimumLevel-1)}).Contains(row.Dungeon));
            Check.True(catalog.MinimumEntryLevel(row.Gate,row.Dungeon,unlocked)==def.MinimumLevel);
            foreach(byte difficulty in def.SelectableDifficulties)
                Check.True(catalog.GetForCharacter(row.Gate,row.Dungeon,unlocked,0,[],difficulty) is {DiscoveredOrdinary:true});
            Check.True(catalog.GetForCharacter(row.Gate,row.Dungeon,unlocked,0,[],255) is null);
            Check.True(catalog.GetForCharacter(row.Gate,row.Dungeon,unlocked,0,[],def.Difficulty,0,1) is null);
            Check.True(catalog.GetForCharacter(-1,row.Dungeon,unlocked,0,[],def.Difficulty) is null);
        }
        foreach(uint id in new uint[]{3200,3201,3202})
            Check.True(catalog.GetForCharacter(30,id,player,0,[],0) is {MinimumLevel:84,PartyLimit:3,EntryFatigueCost:8});
        Check.True(catalog.GetForCharacter(48,5098,player,0,[],2) is {EntryMaterialId:10161610,EntryMaterialCount:5,EntryFatigueCost:0});
        Check.True(catalog.GetForCharacter(201,400000016,player,0,[],2) is {EntryMaterialId:490007844,EntryMaterialCount:1,EntryFatigueCost:30});
        Check.True(catalog.GetForCharacter(49,530,player,0,[],3) is null);
        Check.True(catalog.GetForCharacter(49,530,unlocked,0,[],3) is {EntryMaterialId:10161610,EntryMaterialCount:20});
        Check.True(catalog.GetForCharacter(49,530,unlocked,0,[],3)?.EntryOptions is {} dawn
            &&dawn.Passes.Select(p=>p.Item).SequenceEqual(new uint[]{10306648,490703078,490704555,490013703,490013878}));
        var assault=all.Where(d=>d.Id is >=7320 and <=7336).ToArray();
        Check.True(assault.Length==11&&assault.All(d=>d.EntryOptions is {} opts
            &&opts.Passes.Select(p=>p.Item).SequenceEqual(new uint[]{490704554,490013877})));
        foreach(uint dungeon in new uint[]{291100320,291100322,5349})
        {
            var passes=catalog.GetForCharacter(45,dungeon,unlocked,0,[],2)?.EntryOptions?.Passes;
            Check.True(passes is {} values&&values.Select(p=>p.Item).SequenceEqual(new uint[]{10306643,10309332,490012364,490013702,490013879}));
        }
        Check.True(catalog.GetForCharacter(39,316,unlocked,0,[],3)?.EntryOptions?.Passes.Any(p=>p.Item==10161611)==true);
        foreach(var (gate,id) in new (int,uint)[]{(15,7542),(17,7527),(19,7530),(32,7533),(39,7539)})
        {
            var rift=catalog.GetForCharacter(gate,id,unlocked,0,[],2);
            Check.True(rift?.EntryOptions is {} options&&options.Passes[0].Item==490701702
                &&options.Passes.Any(p=>p.Item==10161613)&&rift.EntryMaterialId==3330);
        }
        Check.True(catalog.GetForCharacter(49,7191,unlocked,0,[],4)?.EntryOptions is {Stones:4} cosmo
            &&cosmo.Passes.Any(p=>p.Item==10307420&&p.Stones==4)&&!cosmo.Passes.Any(p=>p.Item==10161613));
        foreach(var (gate,dungeon,difficulty,count) in new (int,uint,byte,int)[]{(7,50,0,2),(15,86,0,2),(15,92,0,2),(49,291100319,0,6),(49,530,3,7)})
        {
            for(uint seed=0;seed<count;seed++)
                Check.True(catalog.GetForCharacter(gate,dungeon,unlocked,0,[],difficulty,seed) is {} selected
                    &&selected.MazeIndex==seed&&selected.QuestConnections.IsEmpty);
        }
        Check.True(catalog.GetForCharacter(185,10,player,0,[],0) is null);
        Check.True(catalog.GetForCharacter(185,10,unlocked,0,[],0) is {MinimumLevel:17});
        foreach(uint id in new uint[]{100000522,100000523,100000524,100000525})
        {
            Check.True(!catalog.AvailableForCharacter(162,player).Contains(id));
            var selected=new uint[]{0,3000,6000,9000}.Select(seed=>catalog.GetForCharacter(162,id,unlocked,0,[],2,seed)!.MazeIndex);
            Check.True(selected.Distinct().Count()>1);
        }
        Check.True(!all.Any(d=>d.Id is 7300 or 7327 or 400000187 or 5097));
    }
    private static async Task Actual()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var catalog=new LocalDungeonCatalog(resources,quests);
        var boxes=new LocalPvfGiftBoxCatalog(resources);boxes.Prepare([10306645,10309333,490013691]);
        foreach(var (box,ticket,count) in new (uint,uint,uint)[]{(10306645,10306643,1),(10309333,10309332,3),(490013691,490013702,3)})
            Check.True(boxes.Get(box) is {RandomUse:true} definition&&definition.RandomPools.Any(p=>p.DrawCount==1
                &&p.UnavailableReason is null&&p.Entries is [{Weight:>0,Reward:var r}]
                &&r.Template?.TemplateId==ticket&&r.Count==count&&r.UnavailableReason is null));
        var player=TownRouteCatalogTests.Character(100) with {Gameplay=LocalGameplayProfile.Empty with {Initialized=true}};
        CheckDiscovery(catalog,player);
        var ids=new Dictionary<int,uint[]>
        {
            [28]=[9595,9596,9597,9599,9600,9601,9602,9603,9604,9605,9606,9607],
            [41]=[5096],
            [42]=[5054,5055,5056,5057,5058,5059,5060,5061,5062,5064,5065,100000153,100000154,100000155]
        };
        foreach(var (gate,rows) in ids)
        {
            var available=catalog.AvailableForCharacter(gate,player);
            byte minimum=(byte)(gate==42?90:85);
            var under=player with {Level=(byte)(minimum-1)};
            foreach(uint id in rows)
            {
                Check.True(available.Contains(id)&&!catalog.AvailableForCharacter(gate,under).Contains(id));
                var d=catalog.GetForCharacter(gate,id,player with {Level=minimum},0,[],2)!;
                Check.True(d is {Difficulty:2,RoomFatigueCost:0,EntryTicketCount:0,SelectableDifficulties:[2]}&&d.QuestConnections.IsEmpty);
                Check.True(gate switch
                {
                    42=>d is {EntryMaterialId:10099829,EntryMaterialCount:5,EntryFatigueCost:8},
                    28=>d is {EntryMaterialId:3341,EntryMaterialCount:8,EntryFatigueCost:4},
                    _=>d is {EntryMaterialId:0,EntryMaterialCount:0,EntryFatigueCost:15}
                });
                Check.True(catalog.GetForCharacter(gate,id,player,0,[],0) is null);
                Check.True(catalog.GetForCharacter(gate,id,player,0,[],2,1,1) is null);
                Check.True(catalog.GetForCharacter(gate==28?42:28,id,player,0,[],2) is null);
                Check.True(d.Rooms.Single(room=>room.X==d.BossX&&room.Y==d.BossY).Monsters.Any(actor=>actor.BlocksRoom));
                if(id==100000153)Check.True(d.Start.MapId==74089&&d.Rooms.Length==8&&d.Rooms.SelectMany(r=>r.Monsters).Count()==21);
                if(id==9607)Check.True(d.Rooms.Single(room=>room.MapId==310423).Monsters.Single() is {Code:69388,BlocksRoom:true});
            }
        }
        await LocalDungeonSettlementTests.SirocoStages(catalog,new LocalTownRoutes(resources));
        await LocalDungeonSettlementTests.NormalFiendRoute(catalog,new LocalTownRoutes(resources),resources);
    }
}
