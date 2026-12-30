using System.Collections.Immutable;
using System.Buffers.Binary;
using Serve100.Infrastructure.Resources.NativePvf100;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    private sealed class Quests:ILocalQuestCatalog
    {
        internal Dictionary<ushort,LocalQuestDefinition> Rows=new()
        {
            [100]=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc),
            [101]=LocalQuestCatalog.Parse(101,LocalGameplayRulesTests.MeetNpc.Replace("normal","epic",StringComparison.Ordinal)
                .Replace("meet npc","clear map",StringComparison.Ordinal).Replace("100\n[/int data]","201\n[/int data]",StringComparison.Ordinal)
                +"[dungeon info]\n14 -1\n[/dungeon info]\n[pre required quest]\n100\n[/pre required quest]\n")
        };
        public LocalQuestDefinition? Get(ushort id)=>Rows.GetValueOrDefault(id);
        public ImmutableArray<LocalQuestDefinition> All=>Rows.Values.ToImmutableArray();
        public uint ExperienceReward(LocalQuestDefinition q,byte level)=>0;
    }
    private const string World="[dungeon]\n14 [is clear quest] 100 15 [in progress] 101\n[/dungeon]\n[extra map]\n`other`\n[dungeon]\n16 -1\n[/dungeon]\n";
    private const string Room="[monster]\n51 1 0 100 200 0 1 1 `[fixed]` `[boss]`\n[/monster]\n";
    private static string Maze(int map,ushort quest=0)=>"[maze info]\n"+(quest==0?"":"[quest connection]\n0 "+quest+" -1\n")
        +"[size]\n2 1\n[greed]\n`BBEE`\n[map specification]\n`map` 0 0 "+map+" `boss` 1 0 "+(map+1)
        +"\n[/map specification]\n[start map]\n0 0\n[/start map]\n[boss map]\n1 0\n[/boss map]\n";
    private static string Dungeon=>"[minimum required level]\n21\n[basis level]\n23\n"+Maze(100)+Maze(200,101);
    private static LocalMainlineDungeonCatalog Catalog(Quests quests,string? dungeon=null,Func<uint,string>? readMap=null)=>
        LocalMainlineDungeonCatalog.Parse(new Dictionary<int,string>{{20,World},{21,"[dungeon]\n[/dungeon]\n"}},[14U,15U,16U],new HashSet<ushort>{101},quests,
            _=>dungeon??Dungeon,readMap??(_=>Room),code=>code==51,code=>code is 1 or 27011 or 27012);
    private static LocalCharacter Character(Quests quests,bool active=true)=>TownRouteCatalogTests.Character(25,[100]) with
    {
        Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Quests=LocalQuestState.Empty with
        {
            Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(100,1),
            Active=active?ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(101,new(quests.Get(101)!.Hash,[1],ImmutableHashSet<string>.Empty))
                :ImmutableDictionary<ushort,LocalActiveQuest>.Empty
        }}
    };
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("PVF preparation cache restores mainline dungeon rooms and quest gates without reusing owners",PreparationCache);
        yield return ("Wisdom introduction episode requires its accepted quest and keeps unrelated high level mazes closed",WisdomIntroduction);
        yield return ("Wisdom and ordinary episode objectives retain owner and objective refusals",EpisodeObjectives);
        yield return ("Los Chest farming admission preserves Mine Pain Dark aliases quests difficulty fatigue and maze qualification",LosChestFarmingAdmission);
        yield return ("Ghent farming admission binds both difficulties completed quest entry-only fatigue and every maze",GhentAdmission);
        yield return ("Memory Land farming admission preserves gate184 completed quest98 level and native difficulty1 and2",MemoryLandAdmission);
        yield return ("Mainline map display names retain raw references while gameplay strings remain strict",MapNames);
        yield return ("Mainline admission preserves gate level completed and active quest qualifications and frozen hashes",Admission);
        yield return ("Mainline parent hint selects only its accepted qualified child maze and retains blocked failures",ParentHint);
        yield return ("Mainline resources reject disconnected conditional and unavailable quest mazes without ordinary fallback",Failures);
        yield return ("Mainline deterministic placement and resource companions retain native row identities",Placements);
        yield return ("Ordinary and mainline PVF monster levels preserve basis offsets and absolute byte levels",MonsterLevels);
        yield return ("Mainline designated nonzero difficulty retains admission and isolates ordinary reward pools",Difficulty);
        yield return ("Brazier cinematic layer70487 is the only stage for quest3858 and stays a scene rather than an alias",BrazierCinematicLayer);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Actual Ghent North Gate AT-5T native team and placement survive revisit",GhentWalker);
        yield return ("Special material actual dungeon 101 and 190 special objects",SpecialMaterials);
        yield return ("Actual Abaddon opening story 6069 through 6071 checks movie receipts and gate",LocalDungeonSettlementTests.AbaddonStory);
        yield return ("Actual Dark Dimension story gate 187 matches the three quest rooms and excludes repeatable entry",DarkDimensionEpisode);
        yield return ("Actual Poongjin training gate 102 C15 C16 C37 admits room 5000 without fatigue or rewards",PoongjinTraining);
        yield return ("Actual story chain models keep every declared layer",LocalDungeonSettlementTests.StoryChainModels);
        yield return ("Actual story chains advance every layer before completing 3265 7911 7962 7979",LocalDungeonSettlementTests.StoryChains);
        yield return ("Story layer drops use the current scene and actor range",LocalDungeonSettlementTests.StoryLayerDropScenes);
        yield return ("Actual Weiyang 8720 selector entry cinematic proof rollback replay and settlement",LocalDungeonSettlementTests.WeiyangStory);
        yield return ("Actual Soldoros tower episode and Elting Memorial story gates validate quests and rooms",SoldorosEpisode);
        yield return ("Actual standalone quest mazes bind episode mission and side objectives to their PVF selectors",StandaloneQuestMazes);
        yield return ("Actual Ghent story 6371-6378 selects the active quest maze at gate 12 and advances at its boss",GhentStory);
        yield return ("Actual Wisdom introduction episode prepares native route experience rewards and target room progress",WisdomIntroductionResources);
        yield return ("Actual Storm Lane introduction 12171 requires an active story and advances only at Prion",StormLaneIntroduction);
        yield return ("Actual Watcher of Crack 12483 opens its story maze and completes on dungeon clear",WatcherIntroduction);
        yield return ("Actual Sky Castle 12308 uses the swapped battle map at gate 185",SkyCastleSwappedStage);
        yield return ("Actual Wisdom series validates all five quests story layer settlement and repeatable dungeon unlock",WisdomSeriesResources);
        yield return("Actual farming special rewards Ghent Memory Land daily pools epic branches premium materials and frozen replay",GhentSpecialSource);
        yield return ("Actual mainline resources prepare all qualified gates mazes and level100 rewards with explicit coverage gaps",Actual);
    }
    private static Task GhentWalker()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var maps=resources.ReadIndex("map",1048576).Entries;
        var monsters=resources.ReadIndex("monster",1048576).Entries;
        var types=new LocalMonsterObjectTypes(resources,monsters);
        bool native=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            foreach(var (map,index,team) in new (int,int,uint)[]{(92270,13,0),(92271,4,200),(92291,4,200)})
            {
                var dungeon=LocalDungeonCatalog.ParseDefinition(88,"[minimum required level]\n69\n[basis level]\n69\n"+Maze(map),
                    id=>id==map?resources.ReadDungeonMapText(maps[id],1048576):Room,
                    id=>id==51||monsters.ContainsKey(id),0,true,_=>true,types.Lookup)!;
                var room=dungeon.Start;
                var walker=room.Monsters[index];
                Check.True(walker.Code==61235&&!walker.BlocksRoom&&walker.RidableTeam==team);
                var wire=LocalDungeonFlow.WireMonsters(dungeon,room);
                var run=new LocalDungeonWireRun(88,0,1,0,0,0,(uint)map,1,wire);
                var body=LocalDungeonPackets.Start(run);
                int at=19+22*index;
                Check.Equal((uint)index,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+2)));
                Check.Equal(team,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+17)));
                Check.Equal((byte)0,body[at+21]);
                var cached=LocalDungeonPackets.Start(run with {CreateRoom=false});
                Check.Equal(16,cached.Length);
                Check.Equal((byte)0,cached[13]);
            }
        }
        finally{NativeGameCodec.Enabled=native;}
        return Task.CompletedTask;
    }
    private static Task SkyCastleSwappedStage()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var catalog=new LocalDungeonCatalog(resources,quests);
        var quest=quests.Get(12308)!;
        var routes=catalog.PreparedDefinitions();
        Check.True(routes.Single(d=>d.Id==100000006&&d.MazeIndex==3).Rooms.Single(r=>r.MapId==292106929)
            .CinematicLayer is {MapId:100000295,IndependentStage:false},"A route below Sky Castle must keep its cutscene");
        Check.True(routes.Single(d=>d.QuestConnections.Contains(12320)&&d.Id==100000336).Rooms.Single(r=>r.MapId==100001309)
            .CinematicLayer is {MapId:100001310,IndependentStage:true} other&&other.Monsters.Any(m=>m is {Type:3,BlocksRoom:true}));
        var actor=TownRouteCatalogTests.Character(100,3161,12167,12301,12302,12303,12304,12305,12306,12307) with {Job=12};
        actor=actor with {Gameplay=actor.Gameplay with {Initialized=true}};
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,actor.Id,actor.Revision,[]);
        actor=LocalQuestsRules.Accept(actor,assets,quest,quests);
        var dungeon=catalog.GetForCharacter(185,100000326,actor,12308,[12308],0);
        Check.True(dungeon is {MazeIndex:5},string.Join(";",catalog.UnavailableMainlineMazes.Where(r=>r.Dungeon==100000326).Select(r=>r.Reason)));
        var parent=dungeon!.Rooms.Single(r=>r.MapId==100001177);
        Check.True(parent.CinematicLayer is {MapId:100001178,IndependentStage:true} stage&&stage.Monsters.Any(m=>m.BlocksRoom));
        var run=new LocalDungeonState(assets.Owner,1,actor.Id,LocalDungeonPhase.Ready,185,[100000326],dungeon)
            {Room=parent,RunId=Guid.NewGuid(),InCinematicLayer=true};
        LocalQuestsRules.RequireDungeonObjective(quest,run,quests);
        var swapped=run with {Room=parent.CinematicLayer,InCinematicLayer=false};
        Check.Equal(LocalDungeonNavigation.SceneActorBase(run),LocalDungeonNavigation.ActorBase(swapped));
        var actors=new HashSet<int>();
        foreach(var room in LocalWisdomStory.CombatRooms(dungeon))
        {
            int first=LocalDungeonNavigation.ActorBase(run with {Room=room});
            for(int i=0;i<room.Monsters.Length+room.Companions.Length;i++)
                Check.True(actors.Add(first+i),$"Duplicate actor {first+i} in {room.MapId}");
        }
        Check.Equal(9,parent.CinematicLayer!.Monsters.Length);
        Check.Equal((ushort)419,LocalDungeonNavigation.ActorBase(swapped));
        Check.Equal((ushort)428,LocalDungeonNavigation.ActorBase(run with {Room=dungeon.Rooms.Single(r=>r.MapId==100001173)}));
        var before=LocalDungeonCombatRules.AdvanceRoom(actor,assets,run,parent,quests);
        Check.Equal(1U,LocalQuestsRules.Remaining(before,assets,quest,quests));
        var after=LocalDungeonCombatRules.AdvanceRoom(before,assets,swapped,swapped.Room!,quests);
        Check.Equal(0U,LocalQuestsRules.Remaining(after,assets,quest,quests));
        return Task.CompletedTask;
    }
    private static async Task WatcherIntroduction()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();var catalog=new LocalDungeonCatalog(resources,quests);
        // 开放剧情本后，启动时的掉落和付费翻牌准备也会处理它，准备失败会让服务端起不来。
        var story=catalog.PreparedDefinitions().Where(d=>d.Id==100002576).ToArray();Check.True(story.Length>0);
        var items=new LocalPvfItemTemplates(resources);
        new LocalDungeonDropCatalog(resources,items).Prepare(story);
        new LocalDungeonPaidCardRewardCatalog(resources,items).Prepare(story);
        var quest=quests.Get(12483)!;
        Check.True(quest.UnsupportedReason is null,quest.UnsupportedReason??"");Check.Equal(LocalQuestKind.ClearCondition,quest.Kind);
        var actor=TownRouteCatalogTests.Character(100,12196) with {Gameplay=LocalGameplayProfile.Empty with
            {Initialized=true,Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12196,1)}}};
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,actor.Id,actor.Revision,[]);
        Check.True(!catalog.AvailableForCharacter(182,actor).Contains(100002576));
        actor=LocalQuestsRules.Accept(actor,assets,quest,quests);
        Check.True(catalog.AvailableForCharacter(182,actor).Contains(100002576),
            string.Join(";",catalog.UnavailableMainlineMazes.Where(r=>r.Dungeon==100002576).Select(r=>r.Reason)));
        // 12483 没有 [dungeon info]。从选图和入场命令重算资格，不能直接把 [12483] 当作已合格列表传进去。
        Check.True(quest.DestinationDungeons.IsEmpty);
        await using var f=await ActivityFixture.New("watcher-story-entry",(store,inner,_)=>
            new LocalDungeonExecutor(store,new LocalTownRoutes(resources),catalog,inner,store,quests,true));
        var profile=f.Account.Selected! with {Level=100,Gameplay=f.Account.Selected!.Gameplay with {Quests=actor.Gameplay.Quests}};
        LocalAccountSnapshot account;
        using(var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,profile,f.Assets,default))
        {save.Commit();account=save.ProposedAccount;}
        var atGate=account.Selected! with {Town=78,Area=0,X=1048,Y=334,Revision=account.Selected!.Revision+1};
        using(var save=await f.Store.PrepareSaveAsync(account,account with {Selected=atGate,Characters=[atGate]},false,default))
        {save.Commit();account=save.Proposed;}
        await f.Reseed(account);
        using var module=new LocalEntryModule(f.Store,[1],()=>0);
        var routes=module.Routes().Where(r=>r.Key.Opcode is 15 or 16).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        ushort sequence=0;
        async Task Send(ushort opcode,byte[] body)
        {
            f.Frames.Clear();
            var result=await routes[opcode].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,
                ++sequence,false,body,[]),f.Context,default);
            Check.True(f.Frames.Any(p=>p.Class==1&&p.Opcode==opcode&&p.Body[0]==1),result.ToString());
        }
        await Send(15,new byte[4]);
        var permissions=f.Session.Snapshot.Get<LocalDungeonState>()!.Permissions;
        Check.True(permissions.Contains(100002576U)&&!permissions.Contains(100002511U));
        await Send(15,BitConverter.GetBytes(100002576U));
        var request=new byte[21];
        BinaryPrimitives.WriteUInt32LittleEndian(request,100002576);
        BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(9),ushort.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(16),12483);
        await Send(16,request);
        var run=f.Session.Snapshot.Get<LocalDungeonState>()!;
        Check.True(run is {Gate:182,Phase:LocalDungeonPhase.Loading,Definition.Id:100002576});
        Check.True(!catalog.IsQuestDestination(182,100002511,quest)&&!catalog.IsQuestDestination(183,100002576,quest));
        var dungeon=run.Definition!;
        Check.True(dungeon.QuestConnections.SetEquals([12483])&&dungeon.EntryTicketCount==0&&dungeon.Start.MapId==100003453);
        var boss=dungeon.Rooms.Single(r=>r.X==dungeon.BossX&&r.Y==dungeon.BossY);
        Check.True(boss.MapId==100003512&&boss.Monsters.Length==18&&boss.Monsters[17] is {Code:109013276,Type:3,BlocksRoom:true});
        Check.True(boss.Monsters.All(m=>m.Level is >=3 and <=100));
        var room=LocalQuestsRules.AdvanceDungeon(actor,assets,new("watcher:room",100002576,LocalQuestDungeonEventKind.RoomCleared,MapId:100003512),quests);
        Check.Equal(1U,room.Gameplay.Quests.Active[12483].Remaining[0]);
        var other=LocalQuestsRules.AdvanceDungeon(actor,assets,new("watcher:other",100000196,LocalQuestDungeonEventKind.DungeonCleared),quests);
        Check.Equal(1U,other.Gameplay.Quests.Active[12483].Remaining[0]);
        var cleared=LocalQuestsRules.AdvanceDungeon(actor,assets,new("watcher:clear",100002576,LocalQuestDungeonEventKind.DungeonCleared),quests);
        Check.Equal(0U,cleared.Gameplay.Quests.Active[12483].Remaining[0]);
    }
    private static Task StormLaneIntroduction()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();var catalog=new LocalDungeonCatalog(resources,quests);
        var quest=quests.Get(12171)!;
        foreach(byte level in new byte[]{96,100})
        {
            var actor=TownRouteCatalogTests.Character(level,12170) with {Gameplay=LocalGameplayProfile.Empty with
                {Initialized=true,Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12170,1)}}};
            var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,actor.Id,actor.Revision,[]);
            Check.True(!catalog.AvailableForCharacter(182,actor).Contains(100000196));
            actor=LocalQuestsRules.Accept(actor,assets,quest,quests);
            var available=catalog.AvailableForCharacter(182,actor);
            Check.True(available.Contains(100000196),string.Join(";",catalog.UnavailableMainlineMazes.Where(r=>r.Dungeon==100000196).Select(r=>r.Reason)));
            Check.True(!available.Any(LocalStormLaneRules.Supported));
            Check.True(catalog.GetForCharacter(182,100000196,actor,12171,[12171],4) is null);
            Check.True(catalog.GetForCharacter(17,100000196,actor,12171,[12171],0) is null);
            var dungeon=catalog.GetForCharacter(182,100000196,actor,12171,[12171],0)!;
            Check.True(dungeon.QuestConnections.SetEquals([12171])&&dungeon.StoryExperience?.BonusPercents is [2450]);
            var middle=dungeon.Rooms.Single(r=>r.X==1);
            var boss=dungeon.Rooms.Single(r=>r.MapId==100000548);
            Check.True(LocalWisdomStory.StormLayer(dungeon,middle));
            var spawns=LocalDungeonFlow.WireMonsters(dungeon,dungeon.Start);
            Check.True(spawns.Length==8&&spawns.Take(7).All(m=>!m.FriendlyFollower)
                &&spawns[7] is {Code:107001260,FriendlyFollower:true});
            Check.True(LocalDungeonFlow.WireMonsters(dungeon,middle).All(m=>!m.FriendlyFollower));
            bool native=NativeGameCodec.Enabled;
            try
            {
                NativeGameCodec.Enabled=true;
                var packet=LocalDungeonPackets.Start(new(dungeon.Id,0,2,0,0,0,dungeon.Start.MapId,1,spawns));
                for(int i=0;i<8;i++)
                {
                    int team=19+i*22+17;
                    Check.Equal(i==7?0U:100U,BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(team)));
                    Check.Equal((byte)(i==7?1:0),packet[team+4]);
                }
            }
            finally{NativeGameCodec.Enabled=native;}
            var run=new LocalDungeonState(assets.Owner,1,actor.Id,LocalDungeonPhase.Ready,182,[100000196],dungeon){Room=middle,RunId=Guid.NewGuid()};
            var layered=run with {InCinematicLayer=true,InitializedLayers=run.InitializedLayers.Add((1,0))};
            Check.Equal(100000488U,LocalWisdomStory.Room(layered).MapId);
            var loaded=layered with {InitializedRooms=layered.InitializedRooms.Add((0,0)).Add((1,0))};
            StormLayerDeathProof(actor,assets,loaded);
            uint escort=(uint)LocalDungeonNavigation.ActorBase(run with {Room=dungeon.Start})+7;
            var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,escort);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),ushort.MaxValue);body[68]=7;
            var removed=new LocalDungeonDeathCommand(escort,ushort.MaxValue,[..body]);
            Check.True(LocalDungeonCombatRules.IsStoryCompanionRemoval(loaded,middle.CinematicLayer!,removed));
            Check.True(!LocalDungeonCombatRules.IsStoryCompanionRemoval(layered,middle.CinematicLayer!,removed));
            Check.True(!LocalDungeonCombatRules.IsStoryCompanionRemoval(loaded,middle,removed));
            BinaryPrimitives.WriteUInt32LittleEndian(body,escort-1);
            Check.True(!LocalDungeonCombatRules.IsStoryCompanionRemoval(loaded,middle.CinematicLayer!,new(escort-1,ushort.MaxValue,[..body])));
            Check.True(LocalDungeonNavigation.ActorBase(run)<LocalDungeonNavigation.SceneActorBase(layered)
                &&LocalDungeonNavigation.SceneActorBase(layered)<LocalDungeonNavigation.ActorBase(run with {Room=boss}));
            var first=LocalDungeonNavigation.SceneActorBase(layered);
            var partial=layered with {ClearedRooms=layered.ClearedRooms.Add((1,0)),
                DeadActors=Enumerable.Range(first,4).Select(id=>(ushort)id).ToImmutableHashSet()};
            Check.True(!LocalDungeonCombatRules.RoomCleared(partial,middle.CinematicLayer!));
            var cleared=partial with {DeadActors=partial.DeadActors.Add((ushort)(first+4))};
            Check.True(LocalDungeonCombatRules.RoomCleared(cleared,middle.CinematicLayer!));
            Check.Equal(100000548U,LocalDungeonNavigation.Destination(cleared,2,0).MapId);
            Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.Destination(cleared,2,1));
            Check.Equal(1U,LocalDungeonCombatRules.AdvanceRoom(actor,assets,run,middle,quests).Gameplay.Quests.Active[12171].Remaining[0]);
            var done=LocalDungeonCombatRules.AdvanceRoom(actor,assets,run with {Room=boss},boss,quests);
            Check.Equal(0U,done.Gameplay.Quests.Active[12171].Remaining[0]);
            Check.True(!catalog.AvailableForCharacter(182,done).Contains(100000196));
            Check.True(!LocalStormLaneRules.Allowed(done));
        }
        return Task.CompletedTask;
    }
    private static void StormLayerDeathProof(LocalCharacter player,LocalAssetsSnapshot before,LocalDungeonState loaded)
    {
        player=player with {Gameplay=player.Gameplay with {Progression=player.Gameplay.Progression with {Hp=100}}};
        var account=new LocalAccountSnapshot("storm",before.Owner,before.Epoch,LocalEntryPhase.TownReady,[player],player);
        var run=loaded with {ClearedRooms=loaded.ClearedRooms.Add((0,0)).Add((1,0)),RewardLevel=player.Level};
        var room=run.Scene!;
        ushort first=LocalDungeonNavigation.SceneActorBase(run);
        for(int i=0;i<5;i++)
        {
            ushort actor=(ushort)(first+i);
            var raw=new byte[74];
            BinaryPrimitives.WriteUInt32LittleEndian(raw,actor);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(4),player.Id);
            var report=new LocalDungeonDeathCommand(actor,player.Id,[..raw]);
            var nextRun=run with {DeadActors=run.DeadActors.Add(actor)};
            string key=LocalDungeonCombatRules.DeathKey(run,room,actor);
            string input=LocalDungeonCombatRules.Input(account,run,room,actor,room.Monsters[i],report,new string('B',64),0);
            string result=JsonSerializer.Serialize(new LocalDungeonDeathReceiptResult(actor,0,i==4,false,[100000488],0,[0,0,0,0]));
            var receipt=new LocalRewardReceipt(key,input,result);
            var pending=before with {Receipts=before.Receipts.Add(key,receipt)};
            var proof=new LocalBattlePassCombatProof(run,nextRun,room,actor);
            Check.True(proof.Events(account,before,pending).SequenceEqual([new(1)]));
            if(i==0)
            {
                Check.Throws<InvalidDataException>(()=>(proof with {BeforeRun=run with {InitializedLayers=run.InitializedLayers.Clear()}}).Events(account,before,pending));
                Check.Throws<InvalidDataException>(()=>(proof with {NextRun=nextRun with {DungeonCleared=true}}).Events(account,before,pending));
            }
            long revision=before.Revision+1;
            var saved=pending with {Revision=revision,Receipts=pending.Receipts.SetItem(key,receipt with {Revision=revision})};
            proof.ValidateMaterialized(account,before,saved);
            Check.Throws<InvalidDataException>(()=>proof.Events(account,saved,pending));
            before=saved;
            run=nextRun;
        }
        Check.Equal(100000548U,LocalDungeonNavigation.Destination(run,2,0).MapId);
    }
    private static Task DarkDimensionEpisode()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();var catalog=new LocalDungeonCatalog(resources,quests);
        Check.True(new LocalTownRoutes(resources).DungeonGate(77,0)==187);
        foreach(var (id,map,start,target) in new (ushort,uint,uint,uint)[]{
            (12213,100000286,100000976,100000980),(12214,100000286,100000981,100000987),(12216,100000287,100000988,100000995)})
        {
            var quest=quests.Get(id)!;
            var state=LocalQuestState.Empty with
            {
                Cleared=LocalQuestState.Empty.Cleared.Add((ushort)(id-1),1),
                Active=LocalQuestState.Empty.Active.Add(id,LocalQuestsRules.ImportActive(quest,1))
            };
            var actor=TownRouteCatalogTests.Character(100,(ushort)(id-1)) with {Town=77,Area=0,
                Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Quests=state}};
            Check.True(catalog.AvailableForCharacter(187,actor).Contains(map),
                LocalQuestsRules.AcceptanceIssue(actor,quest,quests)??string.Join(" | ",catalog.UnavailableMainlineMazes.Where(r=>r.Dungeon==map)));
            var dungeon=catalog.GetForCharacter(187,map,actor,id,[id],0)!;
            Check.True(dungeon.QuestConnections.SetEquals([id])&&dungeon.Start.MapId==start);
            Check.True(catalog.GetForCharacter(187,map,actor,0,[id],0)==dungeon);
            Check.True(catalog.GetForCharacter(188,map,actor,id,[id],0) is null);
            Check.True(catalog.GetForCharacter(187,map,actor,id,[id],1) is null);
            Check.True(!catalog.AvailableForCharacter(187,actor).Contains(9650));
            LocalCharacter With(LocalQuestState changed)=>actor with {Gameplay=actor.Gameplay with {Quests=changed}};
            foreach(var invalid in new[]{actor with {Level=99},With(state with {Active=state.Active.Clear()}),
                With(state with {Cleared=state.Cleared.Clear()}),With(state with {Cleared=state.Cleared.Add(id,1)}),
                With(state with {Active=state.Active.SetItem(id,state.Active[id] with {Remaining=[0]})}),
                With(state with {Active=state.Active.SetItem(id,state.Active[id] with {ObjectiveHash="stale"})})})
                Check.True(!catalog.AvailableForCharacter(187,invalid).Contains(map));
            var boss=dungeon.Rooms.Single(room=>room.MapId==target);
            var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,actor.Id,actor.Revision,[]);
            var run=new LocalDungeonState(assets.Owner,1,actor.Id,LocalDungeonPhase.Ready,187,[map],dungeon){Room=boss,RunId=Guid.NewGuid()};
            Check.Equal(1U,LocalDungeonCombatRules.AdvanceRoom(actor,assets,run,dungeon.Start,quests).Gameplay.Quests.Active[id].Remaining[0]);
            Check.Equal(0U,LocalDungeonCombatRules.AdvanceRoom(actor,assets,run,boss,quests).Gameplay.Quests.Active[id].Remaining[0]);
        }
        return Task.CompletedTask;
    }
    private static async Task GhentStory()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();var catalog=new LocalDungeonCatalog(resources,quests);
        Check.Equal(12,new LocalTownRoutes(resources).DungeonGate(6,1)!.Value);
        foreach(var (id,first,last,count) in new (ushort,uint,uint,int)[]{
            (6371,35909,35916,8),(6372,35917,35925,9),(6373,35926,35933,8),(6374,35934,35940,7),
            (6375,35941,35948,8),(6376,292101137,292101143,7),(6377,35901,35908,8),(6378,292101549,292101555,7)})
        {
            ushort previous=(ushort)(id-1);
            var quest=quests.Get(id)!;
            Check.True(quest.UnsupportedReason is null,$"Quest {id}: {quest.UnsupportedReason}");
            var state=LocalQuestState.Empty with
            {
                Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(previous,1),
                Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(id,LocalQuestsRules.ImportActive(quest,1))
            };
            var actor=TownRouteCatalogTests.Character(90,previous) with {Town=6,Area=1,Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Quests=state}};
            Check.True(catalog.AvailableForCharacter(12,actor).Contains(5107),
                LocalQuestsRules.AcceptanceIssue(actor,quest,quests)??string.Join(";",catalog.UnavailableMainlineMazes.Where(r=>r.Dungeon==5107).Select(r=>r.Reason)));
            var dungeon=catalog.GetForCharacter(12,5107,actor,id,[id],0)!;
            Check.True(dungeon.MazeIndex==id-6371&&dungeon.Rooms.Length==count&&dungeon.QuestConnections.SetEquals([id]));
            Check.Equal(dungeon,catalog.GetForCharacter(12,5107,actor,0,[id],0));
            Check.True(catalog.GetForCharacter(12,5107,actor,previous,[previous,id],0) is null);
            Check.Equal(first,dungeon!.Start.MapId);
            Check.True(catalog.GetForCharacter(12,5107,actor,id,[id],1) is null);
            Check.True(catalog.GetForCharacter(17,5107,actor,id,[id],0) is null);
            LocalCharacter With(LocalQuestState changed)=>actor with {Gameplay=actor.Gameplay with {Quests=changed}};
            foreach(var denied in new[]{actor with {Level=89},With(state with {Cleared=state.Cleared.Clear()}),
                With(state with {Active=state.Active.Clear()}),With(state with {Cleared=state.Cleared.Add(id,1)}),
                With(state with {Active=state.Active.SetItem(id,state.Active[id] with {Remaining=[0]})}),
                With(state with {Active=state.Active.SetItem(id,state.Active[id] with {ObjectiveHash="stale"})})})
            {
                Check.True(!catalog.AvailableForCharacter(12,denied).Contains(5107));
                Check.True(catalog.GetForCharacter(12,5107,denied,id,[id],0) is null);
            }
            var target=dungeon.Rooms.Single(dungeon.IsBossRoom);
            Check.Equal(last,target.MapId);
            var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,actor.Id,actor.Revision,[]);
            var run=new LocalDungeonState(assets.Owner,1,actor.Id,LocalDungeonPhase.Ready,12,[5107],dungeon){Room=target,RunId=Guid.NewGuid()};
            LocalQuestsRules.RequireDungeonObjective(quest,run,quests);
            Check.Equal((ushort)(id is 6372 or 6374 or 6377?id+1:0),quest.StorySuccessor);
            Check.Equal(1U,LocalDungeonCombatRules.AdvanceRoom(actor,assets,run,dungeon.Start,quests).Gameplay.Quests.Active[id].Remaining[0]);
            Check.Equal(0U,LocalDungeonCombatRules.AdvanceRoom(actor,assets,run,target,quests).Gameplay.Quests.Active[id].Remaining[0]);
            if(id==6372)
            {
                // 实服失败角色：100 级，GM 直接接取 6372，未完成 6371。
                var before=With(LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(4872,1)}) with {Level=100};
                Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Accept(before,assets,quest,quests));
                var broken=before with {Gameplay=before.Gameplay with {Quests=before.Gameplay.Quests with {Active=state.Active}}};
                Check.True(!catalog.AvailableForCharacter(12,broken).Contains(5107));
                var forced=LocalGmQuestRules.Accept(broken,quest,quests);
                Check.True(forced.Gameplay.Quests.Cleared.Keys.ToHashSet().SetEquals([4872,6370,6371]));
                Check.True(ReferenceEquals(state.Active[id],forced.Gameplay.Quests.Active[id]));
                Check.True(LocalGmQuestRules.Accept(before,quest,quests).Gameplay.Quests.Cleared.ContainsKey(6371));
                Check.True(catalog.AvailableForCharacter(12,forced).Contains(5107));
                Check.True(!catalog.AvailableForCharacter(12,forced with {Level=89}).Contains(5107));
                Check.True(!catalog.AvailableForCharacter(12,LocalGmQuestRules.Clear(forced,quest)).Contains(5107));
                await GhentEntry(resources,quests,catalog,forced);
            }
            if(id is 6372 or 6373 or 6374 or 6377)
                await GhentContinuation(resources,quests,catalog,actor,run);
            if(id==6376)Check.True(dungeon.Start.Companions.Any(apc=>apc.Code==12008));
            if(id==6378)
            {
                Check.True(!LocalDungeonCombatRules.MarkerRoomClear(dungeon,target,_=>false));
                Check.True(LocalDungeonCombatRules.MarkerRoomClear(dungeon,target,_=>true));
                Check.True(LocalDungeonCombatRules.MarkerRoomClear(dungeon with {MazeIndex=0},target,_=>true));
                Check.True(!LocalDungeonCombatRules.MarkerRoomClear(dungeon,dungeon.Start,_=>true));
            }
        }
    }
    private static Task MapNames()
    {
        byte[] raw=new byte[20];raw[0]=3;raw[5]=8;raw[10]=3;raw[15]=6;
        for(int i=0;i<4;i++)BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(i*5+1),i);
        string Original(int value)=>value switch {0=>"[map name]",1=>"<missing::name>",2=>"[monster]",_=>"[boss]"};
        string Display(int value)=>value==1?throw new InvalidDataException("missing display registry"):Original(value);
        string text=PvfArchive.DecodeDungeonMapScriptBounded(raw,Original,Display,true,1000);
        Check.True(text.Contains("<missing::name>")&&text.Contains("[boss]"));
        Check.Throws<InvalidDataException>(()=>PvfArchive.DecodeDungeonMapScriptBounded(raw,Original,Display,true,10));
        Check.Throws<InvalidDataException>(()=>PvfArchive.DecodeDungeonMapScriptBounded(raw[..19],Original,Display,true,1000));
        raw[6]=3; // Missing text moved into gameplay field must still fail.
        raw[16]=1;
        Check.Throws<InvalidDataException>(()=>PvfArchive.DecodeDungeonMapScriptBounded(raw,Original,Display,true,1000));
        return Task.CompletedTask;
    }
    private static Task Admission()
    {
        var quests=new Quests();var catalog=Catalog(quests);var c=Character(quests);
        Check.True(catalog.Available(20,c).SequenceEqual(new uint[]{14,15}));
        Check.True(catalog.Available(21,c).IsEmpty);Check.True(!catalog.Issues.Any(i=>i.Dungeon==0));Check.True(catalog.Available(20,c with {Level=20}).IsEmpty);
        Check.Equal((byte?)21,catalog.MinimumEntryLevel(20,14,c with {Level=20}));
        Check.True(catalog.MinimumEntryLevel(21,14,c) is null);
        Check.True(catalog.MinimumEntryLevel(20,15,Character(quests,false)) is null);
        Check.Equal((byte)1,catalog.Get(20,14,c,101,[101])!.MazeIndex);
        Check.Equal((byte)0,catalog.Get(20,14,Character(quests,false),0,[])!.MazeIndex);
        Check.True(catalog.Available(20,Character(quests,false)).SequenceEqual(new uint[]{14}));
        var lost=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=ImmutableDictionary<ushort,byte>.Empty}}};
        Check.True(catalog.MinimumEntryLevel(20,14,lost) is null);
        Check.True(catalog.Available(20,lost).IsEmpty);Check.True(catalog.Get(20,14,lost,0,[]) is null);
        Check.Throws<InvalidDataException>(()=>catalog.Get(20,14,c,101,[]));
        quests.Rows[101]=quests.Rows[101] with {Hash=new string('E',64)};
        Check.Equal((byte)0,catalog.Get(20,14,c,0,[101])!.MazeIndex);
        Check.True(catalog.Issues.Any(i=>i.Dungeon==16&&i.Reason.Contains("selector",StringComparison.Ordinal)));
        return Task.CompletedTask;
    }
    private static Task ParentHint()
    {
        var quests=new Quests();var child=quests.Rows[101];
        var parent=child with {Id=102,Kind=LocalQuestKind.QuestClear,Subtype=2,Data=[103,101],Children=[103,101],Hash=new('B',64)};
        quests.Rows[102]=parent;quests.Rows[103]=child with {Id=103,Parent=102,Hash=new('C',64)};
        quests.Rows[101]=child with {Parent=102};
        var c=Character(quests);c=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
            {Active=c.Gameplay.Quests.Active.Add(102,new(parent.Hash,[1],ImmutableHashSet<string>.Empty)),
             Cleared=c.Gameplay.Quests.Cleared.Add(103,1)}}};
        var catalog=Catalog(quests,"[minimum required level]\n21\n[basis level]\n23\n"+Maze(200,101));
        Check.Equal((byte)0,catalog.Get(20,14,c,102,[101,102])!.MazeIndex);
        Check.True(catalog.Get(20,14,c,102,[102]) is null,"A parent hint cannot accept its child");
        var absent=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.Remove(101)}}};
        Check.True(catalog.Get(20,14,absent,102,[101,102]) is null);
        var unordered=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Remove(103)}}};
        Check.True(catalog.Get(20,14,unordered,102,[101,102]) is null);
        var stale=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active.SetItem(101,
            c.Gameplay.Quests.Active[101] with {ObjectiveHash=new('D',64)})}}};
        Check.True(catalog.Get(20,14,stale,102,[101,102]) is null);
        quests.Rows[101]=child;
        Check.True(Catalog(quests,"[minimum required level]\n21\n[basis level]\n23\n"+Maze(200,101)).Get(20,14,c,102,[101,102]) is null,
            "A parent hint does not fall back to an unrelated accepted quest");
        quests.Rows[101]=child with {Parent=102};
        var blocked=Catalog(quests,readMap:id=>id==201?throw new InvalidDataException("missing child room"):Room);
        Check.Throws<InvalidDataException>(()=>blocked.Get(20,14,c,102,[101,102]));
        return Task.CompletedTask;
    }
    private static Task Failures()
    {
        var entryOnly=LocalDungeonCatalog.ParseDefinition(14,Dungeon+"[use fatigue only start dungeon]\n8\n[/use fatigue only start dungeon]\n",_=>Room,_=>true,0,true)!;
        Check.Equal((ushort)8,entryOnly.EntryFatigueCost);Check.Equal((ushort)0,entryOnly.RoomFatigueCost);
        foreach(string invalid in new[]{"-1","65536","8 1"})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseDefinition(14,Dungeon+"[use fatigue only start dungeon]\n"+invalid+"\n[/use fatigue only start dungeon]\n",_=>Room,_=>true,0,true));
        var q=new Quests();var c=Character(q);
        var catalog=Catalog(q,readMap:id=>id==201?Room+"[ai character]\n1 0 0 0 `[character]` `[normal]` 0 256\n[/ai character]\n":Room);
        Check.True(catalog.Issues.Any(i=>i.Dungeon==14&&i.Maze==1));
        Check.Throws<InvalidDataException>(()=>catalog.Get(20,14,c,101,[101]));
        Check.True(catalog.Get(20,14,Character(q,false),0,[]) is not null);
        var disconnected=Catalog(q,Dungeon.Replace("`BBEE`","`AAAA`",StringComparison.Ordinal));
        Check.True(disconnected.Definitions.IsEmpty&&disconnected.Available(20,c).IsEmpty);
        return Task.CompletedTask;
    }
    private static Task MonsterLevels()
    {
        var quests=new Quests();
        const string header="[minimum required level]\n21\n[basis level]\n130\n";
        string Map(uint id)=>Room.Replace("51 1 0",id%2==0?"51 1 1":"51 0 105",StringComparison.Ordinal);
        var ordinary=LocalDungeonCatalog.ParseDiscovered(14,header+Maze(100),Map,c=>c==51,_=>false);
        Check.True(ordinary is {MinimumLevel:21,BasisLevel:130,Start.Monsters:[{Level:131}]});
        Check.Equal((byte)105,ordinary.Rooms.Single(r=>r.MapId==101).Monsters.Single().Level);
        var main=Catalog(quests,header+Maze(100)+Maze(200,101),Map);
        Check.True(main.Get(20,14,Character(quests),101,[101]) is {Start.Monsters:[{Level:131}]});
        foreach(byte level in new byte[]{1,2,255})
        {
            var d=LocalDungeonCatalog.ParseDiscovered(14,header+Maze(100),
                _=>Room.Replace("51 1 0",$"51 0 {level}",StringComparison.Ordinal),_=>true,_=>false);
            Check.Equal(level,d.Start.Monsters.Single().Level);
        }
        foreach(string invalid in new[]{header.Replace("130","0",StringComparison.Ordinal),header+"[raid dungeon]\n"})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseDiscovered(14,invalid+Maze(100),_=>Room,_=>true,_=>false));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseDiscovered(14,header+Maze(100),
            _=>Room.Replace("51 1 0","51 0 256",StringComparison.Ordinal),_=>true,_=>false));
        return Task.CompletedTask;
    }
    private static Task Placements()
    {
        var q=new Quests();var catalog=Catalog(q,Dungeon.Replace("[start map]\n0 0","[start map]\n0 0 1 0",StringComparison.Ordinal),
            _=>Room+"[ai character]\n27011 1 2 0 `[character]` `[normal]` 0 0 27012 3 4 0 `[character]` `[normal]` 0 0\n[/ai character]\n");
        Check.Equal(4,catalog.Definitions.Length);
        foreach(var d in catalog.Definitions)
        {
            Check.Equal((byte)0,d.Start.X);Check.Equal(2,d.Start.Companions.Length);
            Check.Equal((byte)1,d.Start.Companions[1].ScriptIndex);Check.True(d.Start.Companions.All(c=>c.CreditsPlayerKills&&c.Level==23&&c.Type==5));
        }
        var scripted=Catalog(q,readMap:_=>Room.Replace("`[boss]`","`[dummy]` `[boss]`",StringComparison.Ordinal)
            +"[passive object]\n0 1 2 0 77 3 4 0\n[/passive object]\n");
        Check.True(scripted.Definitions.Length>0);
        Check.True(scripted.Definitions.All(d=>d.Start.Monsters.Single().Type==3
            &&d.Start.PassiveObjectCodes.SequenceEqual(new uint[]{0,77})));
        Check.True(Catalog(q,readMap:_=>Room.Replace("`[boss]`","`[unknown]` `[boss]`",StringComparison.Ordinal)).Definitions.IsEmpty);
        foreach(var (tag,type) in new (string,byte)[]{("`[NPC]` 1069 `[boss]`",3),
            ("`[displayhuntdummy]` `[boss]`",3),("`[champion]` 0",1),("`[super champion]` 0",2)})
        {
            var modified=Catalog(q,readMap:_=>Room.Replace("`[boss]`",tag,StringComparison.Ordinal));
            Check.True(modified.Definitions.Length>0&&modified.Definitions.All(d=>d.Start.Monsters.Single().Type==type));
        }
        foreach(string bad in new[]{"`[champion]` 1 123","`[champion]`","`[NPC]` `[boss]`","`[unknown]`"})
            Check.True(Catalog(q,readMap:_=>Room.Replace("`[boss]`",bad,StringComparison.Ordinal)).Definitions.IsEmpty);
        byte[] zeroBody=new byte[74];zeroBody[4]=255;zeroBody[5]=255;
        Check.True(!LocalDungeonCombatRules.PassiveBodyMatches(new(0,ushort.MaxValue,zeroBody.ToImmutableArray())));
        return Task.CompletedTask;
    }
    private static Task Difficulty()
    {
        var quests=new Quests();var c=Character(quests);
        foreach(int difficulty in new[]{1,2,3,4})
        {
            var catalog=Catalog(quests,"[designate dungeon difficulty]\n"+difficulty+"\n"+Dungeon);
            Check.True(catalog.Definitions.Length>0&&catalog.Definitions.All(d=>d.Difficulty==difficulty&&!d.UsesOrdinaryRewards));
            var definition=catalog.Get(20,14,c,101,[101])!;
            Check.True(!definition.DisableExperience&&!definition.DisableDrops&&!definition.DisableClearReward,
                "Reward-pool eligibility does not rewrite native flags or the local monster EXP policy");
            var room=definition.Rooms.Single(r=>r.MapId==201);
            var run=new LocalDungeonState(Guid.NewGuid(),1,c.Id,LocalDungeonPhase.Ready,20,[14],definition){Room=room};
            var changed=LocalDungeonCombatRules.AdvanceRoom(c,new(run.Owner,1,c.Id,0,[]),run,room,quests);
            Check.Equal(0U,changed.Gameplay.Quests.Active[101].Remaining[0]);
        }
        Check.True(Catalog(quests,"[designate dungeon difficulty]\n5\n"+Dungeon).Definitions.IsEmpty);
        return Task.CompletedTask;
    }

    private static Task BrazierCinematicLayer()
    {
        const string maze="[maze info]\n[quest connection]\n0 3858 -1\n[clear condition]\n[destroy object]\n69292 1\n[/clear condition]\n"
            +"[size]\n4 2\n[greed]\n`BBBBBBBB`\n[map specification]\n`map` 0 1 70475 `boss` 3 1 70484 `layered` 3 1 70487\n[/map specification]\n"
            +"[start map]\n0 1\n[/start map]\n[boss map]\n3 1\n[/boss map]\n";
        // 目标迷宫是第4段（index3），前面保留空段只为对齐原生 maze 序号。
        string dungeon="[basis level]\n89\n[maze info]\n[maze info]\n[maze info]\n"+maze;
        const string boss="[monster]\n70201 1 0 543 228 0 1 1 `[fixed]` `[boss]`\n[/monster]\n"
            +"[ai character]\n56501 146 143 0 `[character]` `[normal]` 0 0\n[/ai character]\n";
        const string stage="[passive object]\n69292 279 274 0\n[/passive object]\n";
        LocalDungeonDefinition Parse(string layer,string connection="0 3858 -1")=>LocalDungeonCatalog.ParseDefinition(193,
            dungeon.Replace("0 3858 -1",connection, StringComparison.Ordinal),
            id=>id==70484?boss:id==70487?layer:"",code=>code==70201,3,true,code=>code==56501)!;
        var definition=Parse(stage);var room=definition.Rooms.Single(r=>r.X==3&&r.Y==1);
        Check.Equal(70484U,room.MapId);Check.Equal(70487U,room.CinematicLayer!.MapId);
        Check.True(room.CinematicLayer.Monsters.IsEmpty&&room.CinematicLayer.PassiveObjectCodes.Contains(69292));
        Check.True(!room.MapAliases.Contains(70487U));
        Check.True(room.Monsters.Single() is {Code:70201,Type:3,Dummy:false,BlocksRoom:true});
        Check.Throws<InvalidDataException>(()=>Parse(stage,"0 3857 -1"));
        Check.Throws<InvalidDataException>(()=>Parse(stage+"[monster]\n70202 1 0 0 0 0 1 1 `[fixed]` `[normal]`\n[/monster]\n"));
        Check.Throws<InvalidDataException>(()=>Parse(stage.Replace("69292","69293",StringComparison.Ordinal)));
        return Task.CompletedTask;
    }

    private static Task Actual()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();MainlineQuestResourceTests.ActualResources(quests);MainlineQuestionTests.ActualResources(quests);MainlineHuntSelectorTests.ActualResources(quests);
        var towns=new LocalTownRoutes(resources);MainlineNpcRangeTests.ActualResources(quests,towns);
        MainlineChildNpcRangeTests.ActualResources(quests,towns);
        var catalog=new LocalDungeonCatalog(resources,quests);var definitions=catalog.PreparedDefinitions();
        var noire=definitions.Single(d=>d.Id==239&&d.MazeIndex==2);
        var noireRoom=noire.Rooms.Single(r=>r.MapId==70168);
        Check.True(LocalNoireCinematic.SharedLayer(noire,noireRoom));Check.True(LocalNoireCinematic.Quest(quests.Get(3275)!));
        Check.Equal(1,noireRoom.CinematicDestroys.Length);Check.Equal(426U,noireRoom.CinematicDestroys[0].Movie);
        Check.Equal((byte)0,noireRoom.CinematicDestroys[0].Index);Check.True(noireRoom.CinematicDestroys[0].TriggerIndex is null);
        var treant=definitions.Single(d=>d.Id==164&&d.MazeIndex==4&&d.QuestConnections.SetEquals([3498]));
        var treantRoom=treant.Rooms.Single(r=>r.MapId==91638);
        Check.True(LocalDungeonCombatRules.TreantBreedingRoom(treantRoom));
        Check.Equal(8,treantRoom.Monsters.Length);
        var guardQuest=quests.Get(3265)!;
        Check.Equal(LocalQuestKind.ClearMap,guardQuest.Kind);Check.True(guardQuest.Data.SequenceEqual(new[]{70174}));
        var guardDungeon=definitions.Single(d=>d.Id==154&&d.QuestConnections.Contains(3265));
        var guardRoom=guardDungeon.Rooms.Single(r=>r.X==1&&r.Y==0);
        Check.Equal(70138U,guardRoom.MapId);Check.True(LocalDungeonNavigation.Stages(guardRoom).Select(r=>r.MapId).SequenceEqual([70138U,70172U,70173U,70174U]));
        guardRoom=LocalDungeonNavigation.Stages(guardRoom).Last();
        var guardActor=TownRouteCatalogTests.Character(49,3264);
        guardActor=guardActor with {Gameplay=guardActor.Gameplay with {Initialized=true,Quests=guardActor.Gameplay.Quests with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(3265,new(guardQuest.Hash,[1],ImmutableHashSet<string>.Empty))}}};
        var guardOwner=Guid.NewGuid();var guardAssets=new LocalAssetsSnapshot(guardOwner,1,guardActor.Id,guardActor.Revision,[]);
        var guardRun=new LocalDungeonState(guardOwner,1,guardActor.Id,LocalDungeonPhase.Ready,5,[154],guardDungeon){Room=guardRoom,RunId=Guid.NewGuid()};
        Check.Equal(1U,LocalDungeonCombatRules.AdvanceRoom(guardActor,guardAssets,guardRun,guardDungeon.Start,quests).Gameplay.Quests.Active[3265].Remaining[0]);
        var guardCleared=LocalDungeonCombatRules.AdvanceRoom(guardActor,guardAssets,guardRun,guardRoom,quests);
        Check.Equal(0U,guardCleared.Gameplay.Quests.Active[3265].Remaining[0]);
        Check.Equal(1,guardCleared.Gameplay.Quests.Active[3265].Receipts.Count);
        Check.Equal(1,LocalDungeonCombatRules.AdvanceRoom(guardCleared,guardAssets,guardRun,guardRoom,quests).Gameplay.Quests.Active[3265].Receipts.Count);
        // 674/675 pin 勇士(2) in the hunt row and in [dungeon info]; the row is a minimum,
        // so 王者(3) also counts while 普通/冒险 stay rejected.
        foreach(var (id,data) in new (ushort,int[])[]{
            (674,[163,2,63021,1,163,2,59018,1,163,2,59046,1]),(675,[82,2,61710,1,82,2,56503,1,82,2,56502,1])})
        {
            var difficultyQuest=quests.Get(id)!;
            Check.True(difficultyQuest.UnsupportedReason is null,id+": "+(difficultyQuest.UnsupportedReason??"null"));
            Check.Equal(LocalQuestKind.HuntMonster,difficultyQuest.Kind);
            Check.True(difficultyQuest.Data.SequenceEqual(data),string.Join(",",difficultyQuest.Data));
            Check.Equal(data[0],difficultyQuest.DestinationDungeons.Single());
            var difficultyActor=TownRouteCatalogTests.Character(100) with {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,
                Quests=LocalQuestState.Empty with {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(id,
                    new(difficultyQuest.Hash,ImmutableArray.Create(1U,1U,1U),ImmutableHashSet<string>.Empty))}}};
            var difficultyAssets=new LocalAssetsSnapshot(Guid.NewGuid(),1,difficultyActor.Id,difficultyActor.Revision,[]);
            foreach(int difficulty in new[]{2,3})
                Check.Equal(0U,LocalQuestsRules.AdvanceDungeon(difficultyActor,difficultyAssets,
                    new($"difficulty-{id}-{difficulty}",data[0],LocalQuestDungeonEventKind.MonsterKilled,data[2],Difficulty:difficulty),quests)
                    .Gameplay.Quests.Active[id].Remaining[0]);
            foreach(int difficulty in new[]{0,1})
                Check.True(ReferenceEquals(difficultyActor,LocalQuestsRules.AdvanceDungeon(difficultyActor,difficultyAssets,
                    new($"below-{id}-{difficulty}",data[0],LocalQuestDungeonEventKind.MonsterKilled,data[2],Difficulty:difficulty),quests)));
        }
        QuestDungeonCompletionTests.MixedActualResources(quests,catalog);
        Check.True(definitions.Select(d=>d.Id).Distinct().Count()>100);Check.True(definitions.Length>300&&definitions.Length<=4096);
        foreach(uint id in new uint[]{14,15,17,21,31,80,310,291100268,100000325})Check.True(definitions.Any(d=>d.Id==id));
        Check.True(definitions.Any(d=>d.Id==190&&d.QuestConnections.Contains(3838)));
        // I-0122：能源熔炉(193) maze3 Boss 房(3,1) 的剧情舞台层70487：钢铁意志-耐梅盖特
        // 死亡后客户端切层播放电影2710（quest3858 [look cinematic]）。
        var brazier=definitions.Single(d=>d.Id==193&&d.MazeIndex==3);
        var brazierRoom=brazier.Rooms.Single(r=>r.X==3&&r.Y==1);
        Check.Equal(70484U,brazierRoom.MapId);
        Check.Equal(70487U,brazierRoom.CinematicLayer!.MapId);
        Check.True(brazierRoom.CinematicLayer.Monsters.IsEmpty);
        Check.True(!brazierRoom.MapAliases.Contains(70487U));
        Check.True(brazierRoom.Monsters.Any(m=>m is {Code:70201,Type:3,Dummy:false,BlocksRoom:true}));
        var brazierMovie=quests.Get(3858)!;
        Check.True(brazierMovie.DungeonCinematicTarget is {Movie:2710,Map:70487});
        Check.True(LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(brazier)).Any(r=>r.MapId==70487U));
        Check.True(definitions.SelectMany(d=>d.Rooms).SelectMany(r=>r.Monsters).Any(m=>m.Level==100));
        var ordinary=definitions.Where(d=>d.UsesOrdinaryRewards).ToArray();
        var destructionSong=definitions.Single(d=>d.Id==100002476);
        var cinematicRoom=destructionSong.Rooms.Single(room=>room.MapId==100003288);
        Check.True(cinematicRoom.Monsters.Single().Code==109013068&&!cinematicRoom.Monsters[0].BlocksRoom);
        var anton=definitions.Single(d=>d.Id==233);
        Check.Equal((byte)1,anton.MazeIndex);Check.True(anton.QuestConnections.SetEquals([3778]));
        Check.True(anton.Rooms.Select(room=>room.MapId).ToHashSet().SetEquals(new uint[]{310064,310065}));
        Check.Equal((byte)2,anton.Difficulty);Check.True(!anton.UsesOrdinaryRewards&&!anton.DisableExperience);
        var antonQuest=quests.Get(3778)!;Check.Equal(LocalQuestKind.ClearMap,antonQuest.Kind);
        var actor=TownRouteCatalogTests.Character(84,3777);
        actor=actor with {Gameplay=actor.Gameplay with {Initialized=true,Quests=actor.Gameplay.Quests with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(3778,new(antonQuest.Hash,[1],ImmutableHashSet<string>.Empty))}}};
        Check.Equal(anton,catalog.GetForCharacter(28,233,actor,3778,[3778],0));
        // 客户端剧情入场包发送 difficulty=0；固定难度2的任务迷宫按 hint 命中固定难度进入。
        Check.Equal(anton,anton.SelectEnterDifficulty(3778,0));
        Check.Equal(anton,anton.SelectEnterDifficulty(3778,2));
        Check.True(anton.SelectEnterDifficulty(9999,0) is null);
        Check.True(anton.SelectEnterDifficulty(3778,1) is null);
        var target=anton.Rooms.Single(room=>LocalDungeonCombatRules.RoomMaps(room).Contains(310065U));
        var owner=Guid.NewGuid();var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[actor],actor);
        var assets=new LocalAssetsSnapshot(owner,1,actor.Id,actor.Revision,[]);
        var antonRun=new LocalDungeonState(owner,1,actor.Id,LocalDungeonPhase.Ready,20,[233],anton){Room=target,RunId=Guid.NewGuid()};
        Check.Equal(0U,LocalDungeonCombatRules.AdvanceRoom(actor,assets,antonRun,target,quests).Gameplay.Quests.Active[3778].Remaining[0]);
        var noItems=LocalQuestDrops.Plan(account,assets,antonRun,"difficulty2",target.Monsters[0].Code,1,quests,null);
        Check.True(noItems.Grants.IsEmpty&&noItems.Receipt is null);

        Check.Equal(ordinary.Length,ordinary.Select(d=>(d.Id,d.MazeIndex)).Distinct().Count());
        // Ruby Curse 按 ResourceVariant 区分同一迷宫的不同资源；共享迷宫约束只看同一变体。
        foreach(var shared in definitions.GroupBy(d=>(d.Id,d.MazeIndex,d.ResourceVariant)).Where(g=>g.Count()>1))
            Check.True(shared.All(d=>!d.UsesOrdinaryRewards)&&shared.Select(d=>d.ResourceHash).Distinct().Count()==1,
                "Only advancement quest qualifications may share an identical frozen maze: "+
                string.Join(" | ",shared.Select(d=>$"id={d.Id} maze={d.MazeIndex} diff={d.Difficulty} ord={d.UsesOrdinaryRewards} quests=[{string.Join(",",d.QuestConnections)}] hash={d.ResourceHash[..Math.Min(8,d.ResourceHash.Length)]}")));
        Check.True(catalog.UnavailableMainlineMazes.All(issue=>issue.Dungeon is 45 or 233 or 517),
            "Matched PVF introduced an unexpected mainline resource gap");
        Check.True(ordinary.Where(d=>d.Id<100000000||d.Id==100000325).All(d=>d.Difficulty==0));
        var items=new LocalPvfItemTemplates(resources);
        items.Prepare(quests.All.SelectMany(q=>q.DropRules).Select(r=>r.Template).Distinct());
        MainlineQuestDropTests.ActualResources(quests,items);
        var drops=new LocalDungeonDropCatalog(resources,items);drops.Prepare(definitions);
        Check.True(drops.PreparedLevels.Contains(100));
        var paid=new LocalDungeonPaidCardRewardCatalog(resources,items);paid.Prepare(definitions);
        GhentActual(resources,catalog,drops,paid);
        MemoryLandActual(resources,catalog,drops,paid);
        File.WriteAllText(Path.Combine(Program.Work,"mainline-coverage.json"),JsonSerializer.Serialize(new
        {
            Dungeons=definitions.Select(d=>d.Id).Distinct().Order(),Mazes=definitions.Select(d=>(d.Id,d.MazeIndex)).Distinct().Count(),QualifiedDefinitions=definitions.Length,
            Rooms=definitions.GroupBy(d=>(d.Id,d.MazeIndex)).Sum(g=>g.First().Rooms.Length),Levels=drops.PreparedLevels,Issues=catalog.UnavailableMainlineMazes,
            UnsupportedQuests=quests.All.Where(q=>q.UnsupportedReason is not null).Select(q=>new{q.Id,q.UnsupportedReason}),
            ClientUI="NOT_OBSERVED"
        },new JsonSerializerOptions{WriteIndented=true}));
        return Task.CompletedTask;
    }
}
