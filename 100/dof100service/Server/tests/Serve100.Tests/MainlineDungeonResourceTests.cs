using System.Collections.Immutable;
using System.Buffers.Binary;
using Serve100.Infrastructure.Resources.NativePvf100;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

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
        yield return ("PVF dungeon completion pool uses native quantity and weight fields",NativeCompletionPool);
        yield return ("PVF secret shop preserves native NPC selection denominator and mode pools",NativeSecretShopGraph);
        yield return ("Farming challenge admission preserves all seven native identities stages level100 solo locks and ordinary reward isolation",FarmingChallengeAdmission);
        yield return ("Los Chest farming admission preserves Mine Pain Dark aliases quests difficulty fatigue and maze qualification",LosChestFarmingAdmission);
        yield return ("Ghent farming admission binds both difficulties completed quest entry-only fatigue and every maze",GhentAdmission);
        yield return ("Memory Land farming admission preserves gate184 completed quest98 level and native difficulty1 and2",MemoryLandAdmission);
        yield return ("Memory Land final room keeps only the named Boss that was not defeated",MemoryBossSync);
        yield return ("Mainline map display names retain raw references while gameplay strings remain strict",MapNames);
        yield return ("Mainline admission preserves gate level completed and active quest qualifications and frozen hashes",Admission);
        yield return ("Mission collection maze admission requires its explicit in-progress selector and current accepted owner",MissionCollectionEntry);
        yield return ("Mainline resources reject disconnected conditional and unavailable quest mazes without ordinary fallback",Failures);
        yield return ("Mainline deterministic placement and resource companions retain native row identities",Placements);
        yield return ("Mainline ordinary difficulty selection follows PVF flags without overriding quest maze ownership",OrdinaryDifficultySelection);
        yield return ("Mainline ordinary difficulty source accepts identical declarations and rejects malformed disabled or conflicting flags",OrdinaryDifficultyFlags);
        yield return ("Mainline designated nonzero difficulty retains admission and isolates ordinary reward pools",Difficulty);
        yield return ("Dungeon hell capability reads a global numeric value rather than maze presence",HellCapability);
    }
    private static Task NativeCompletionPool()
    {
        const string source="[dungeon cash item]\n100000002 2\n10312874 0 42000 0 5 400\n10312874 0 28000 0 5 300\n10312874 0 28000 0 5 300\n10313056 0 1000 0 4 50000\n10313055 0 1000 0 1 49000\n[/dungeon cash item]\n";
        var tables=LocalDungeonPvFRewardCatalog.Parse(source);
        Check.True(tables.ContainsKey((100000002U,(byte)2)));
        var pool=tables[(100000002U,(byte)2)];
        Check.Equal((byte)2,pool.SelectionCount);
        Check.Equal(5,pool.Rows.Length);
        Check.Equal((uint)5,pool.Rows[0].Quantity);
        Check.Equal((uint)400,pool.Rows[0].Weight);
        Check.Equal((uint)100000,pool.Rows.Aggregate(0U,(sum,row)=>checked(sum+row.Weight)));
        Check.Equal(1,pool.Rows.Count(row=>row.Item==10313056&&row.Quantity==4&&row.Weight==50000));
        return Task.CompletedTask;
    }
    private static Task NativeSecretShopGraph()
    {
        const string source="""
[dungeon npc]
2 100000176 1000 9000 8990 8980 8970 8960 100000176 1002 1000 1010 1020 1030 1040
[/dungeon npc]
[npc]
1002
[dungeon]
100000176 1 10312874 0 42000 0 5 400 100100001 0 2500000 0 1 3
[/dungeon item]
[dungeon cash item]
100000176 1 10312874 0 42000 0 5 400
[/dungeon cash item]
[dungeon item difficulty]
100000176 1 2 1 10312874 0 42000 0 5 1746
[/dungeon item difficulty]
[/npc]
""";
        var graph=LocalDungeonPvFRewardCatalog.ParseNative(source);
        Check.Equal(2,graph.NpcChoices.Length);
        Check.Equal((uint)1000,graph.NpcChoices[0].Npc);Check.Equal((uint)1002,graph.NpcChoices[1].Npc);
        Check.Equal((uint)10000,graph.NpcChoices.Sum(row=>row.Weights[0]));
        Check.Equal((uint)10000,graph.NpcChoices.Sum(row=>row.Weights[4]));
        Check.True(graph.DungeonItems.ContainsKey((1002U,100000176U)));
        Check.Equal((byte)1,graph.DungeonItems[(1002U,100000176U)].SelectionCount);
        Check.Equal((uint)100100001,graph.DungeonItems[(1002U,100000176U)].Rows.Single(row=>row.Item>100000000).Item);
        Check.True(graph.CashItems.ContainsKey((1002U,100000176U)));
        Check.Equal(1,graph.DifficultyItems.Length);
        Check.Equal((uint)1002,graph.DifficultyItems[0].Npc);
        Check.Equal((byte)2,graph.DifficultyItems[0].SelectionCount);
        Check.Equal((byte)1,graph.DifficultyItems[0].Variant);
        return Task.CompletedTask;
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Actual PVF secret shop preserves dungeon NPC selection and challenge source contexts",ActualNativeSecretShopGraph);
        yield return("Actual farming special rewards Ghent Memory Land daily pools epic branches premium materials and frozen replay",GhentSpecialSource);
        yield return ("Actual mainline resources prepare all qualified gates mazes and level100 rewards with explicit coverage gaps",Actual);
    }
    private static Task ActualNativeSecretShopGraph()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var graph=LocalDungeonPvFRewardCatalog.ParseNative(resources.ReadText("etc/secretshop.etc",1024*1024));
        foreach(uint dungeon in new uint[]{100000002,100000176,100000177,100000178,100000179,100000180,100000181,100000199,100000209,100000210,100000211,100000212,100000214,100000215})
        {
            var rows=graph.NpcChoices.Where(row=>row.Dungeon==dungeon).ToArray();Check.True(rows.Length>=2,"Missing native dungeon NPC rows: "+dungeon);
            for(int difficulty=0;difficulty<5;difficulty++)Check.Equal(10000,rows.Sum(row=>(long)row.Weights[difficulty]));
        }
        Check.True(graph.DifficultyItems.Any(row=>row.Dungeon==100000214&&row.Variant==1&&row.Rows.Any(item=>item.Item==10312874)));
        Check.True(graph.DifficultyItems.Any(row=>row.Dungeon==100000214&&row.Rows.Any(item=>item.Item==10313659)));
        Check.True(graph.DifficultyItems.Any(row=>row.Npc==1002&&row.Dungeon==100000214));
        Check.True(graph.DifficultyItems.Any(row=>row.Npc==1004&&row.Dungeon==100000214));
        Check.True(graph.DungeonItems.ContainsKey((1002U,100000176U)));
        Check.True(graph.CashItems.ContainsKey((1002U,100000176U)));
        Check.True(graph.NpcChoices.Any(row=>row.Dungeon==100000214&&row.Npc==1002&&row.Weights[0]==100));
        Check.True(graph.NpcChoices.Any(row=>row.Dungeon==100000214&&row.Npc==1004&&row.Weights[4]==104));
        return Task.CompletedTask;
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
        Check.Equal((byte)1,catalog.Get(20,14,c,101,[101])!.MazeIndex);
        Check.Equal((byte)0,catalog.Get(20,14,Character(quests,false),0,[])!.MazeIndex);
        Check.True(catalog.Available(20,Character(quests,false)).SequenceEqual(new uint[]{14}));
        var lost=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=ImmutableDictionary<ushort,byte>.Empty}}};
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
            Check.True(definition.AllowsOrdinaryMonsterDrops,
                "A PVF difficulty maze without [disable drop item] keeps the native monster ground-drop path");
            var room=definition.Rooms.Single(r=>r.MapId==201);
            var run=new LocalDungeonState(Guid.NewGuid(),1,c.Id,LocalDungeonPhase.Ready,20,[14],definition){Room=room};
            var changed=LocalDungeonCombatRules.AdvanceRoom(c,new(run.Owner,1,c.Id,0,[]),run,room,quests);
            Check.Equal(0U,changed.Gameplay.Quests.Active[101].Remaining[0]);
        }
        Check.True(Catalog(quests,"[designate dungeon difficulty]\n5\n"+Dungeon).Definitions.IsEmpty);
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
        var guardQuest=quests.Get(3265)!;
        Check.Equal(LocalQuestKind.ClearMap,guardQuest.Kind);Check.True(guardQuest.Data.SequenceEqual(new[]{70174}));
        var guardDungeon=definitions.Single(d=>d.Id==154&&d.QuestConnections.Contains(3265));
        var guardRoom=guardDungeon.Rooms.Single(r=>r.X==1&&r.Y==0);
        Check.Equal(70138U,guardRoom.MapId);Check.True(guardRoom.MapAliases.SetEquals(new uint[]{70172,70173,70174}));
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
        QuestDungeonCompletionTests.MixedActualResources(quests,catalog);
        ActualOrdinaryDifficultyEntry(resources,quests,catalog,definitions);
        ActualMissionCollectionEntry(quests,catalog,definitions);
        Check.True(definitions.Select(d=>d.Id).Distinct().Count()>100);Check.True(definitions.Length>300&&definitions.Length<=4096);
        foreach(uint id in new uint[]{14,15,17,21,31,80,310,291100268,100000325})Check.True(definitions.Any(d=>d.Id==id));
        Check.True(definitions.Any(d=>d.Id==190&&d.QuestConnections.Contains(3838)));
        Check.True(definitions.SelectMany(d=>d.Rooms).SelectMany(r=>r.Monsters).Any(m=>m.Level==100));
        var ordinary=definitions.Where(d=>d.UsesOrdinaryRewards).ToArray();
        Check.True(ordinary.All(d=>d.Difficulty==0||LocalFarmingDungeonRules.Challenge(d.Id)&&d.Difficulty==4
            &&d.ChallengeStages.SequenceEqual(new ushort[]{1,2})));
        var anton=definitions.Single(d=>d.Id==233&&d.QuestConnections.Contains(3778));
        Check.Equal((byte)2,anton.Difficulty);Check.True(!anton.UsesOrdinaryRewards&&!anton.DisableExperience);
        Check.True(anton.AllowsOrdinaryMonsterDrops&&!anton.DisableDrops,
            "Anton designated difficulty retains PVF ordinary monster drops while clear rewards stay isolated");
        var antonQuest=quests.Get(3778)!;Check.Equal(LocalQuestKind.ClearMap,antonQuest.Kind);
        var actor=TownRouteCatalogTests.Character(84,3777);
        actor=actor with {Gameplay=actor.Gameplay with {Initialized=true,Quests=actor.Gameplay.Quests with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(3778,new(antonQuest.Hash,[1],ImmutableHashSet<string>.Empty))}}};
        var target=anton.Rooms.Single(room=>LocalDungeonCombatRules.RoomMaps(room).Contains(310065U));
        var owner=Guid.NewGuid();var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[actor],actor);
        var assets=new LocalAssetsSnapshot(owner,1,actor.Id,actor.Revision,[]);
        var antonRun=new LocalDungeonState(owner,1,actor.Id,LocalDungeonPhase.Ready,20,[233],anton){Room=target,RunId=Guid.NewGuid()};
        Check.Equal(0U,LocalDungeonCombatRules.AdvanceRoom(actor,assets,antonRun,target,quests).Gameplay.Quests.Active[3778].Remaining[0]);
        var noItems=LocalQuestDrops.Plan(account,assets,antonRun,"difficulty2",target.Monsters[0].Code,1,quests,null);
        Check.True(noItems.Grants.IsEmpty&&noItems.Receipt is null);

        Check.Equal(ordinary.Length,ordinary.Select(d=>(d.Id,d.MazeIndex)).Distinct().Count());
        foreach(var shared in definitions.GroupBy(d=>(d.Id,d.MazeIndex)).Where(g=>g.Count()>1))
            Check.True(shared.All(d=>!d.UsesOrdinaryRewards)&&shared.Select(d=>d.ResourceHash).Distinct().Count()==1,
                "Only advancement quest qualifications may share an identical frozen maze");
        Check.True(catalog.UnavailableMainlineMazes.All(issue=>issue.Dungeon is 45 or 233 or 517),
            "Matched PVF introduced an unexpected mainline resource gap");
        var items=new LocalPvfItemTemplates(resources);
        items.Prepare(quests.All.SelectMany(q=>q.DropRules).Select(r=>r.Template).Distinct());
        MainlineQuestDropTests.ActualResources(quests,items);
        var drops=new LocalDungeonDropCatalog(resources,items);drops.Prepare(definitions);
        Check.True(drops.FirstHuntPolicy is not null);
        foreach(var definition in definitions)Check.True(drops.FirstHuntPolicy!.Matches(definition));
        Check.Equal(0,drops.FarmingBossTemplateCount);
        Check.True(drops.IndependentDropRecordCount>0&&drops.IndependentDropSupportedRecordCount>0);
        Check.Equal(5,drops.SecondarySourceCount);
        Check.True(drops.NativeControlLoaded);
        var pvfRewards=LocalDungeonPvFRewardCatalog.Prepare(resources,items,definitions);
        Check.True(drops.PreparedLevels.Contains(100));
        AssertOrdinaryBossDrops(drops,pvfRewards,definitions);
        ActualApcSources(drops,definitions);
        var restricted=definitions.SelectMany(d=>d.Rooms.SelectMany(room=>room.Monsters
            .Where(m=>m.Code==109011603&&m.BlocksRoom).Select(m=>(d,room,m)))).ToArray();
        Check.Equal(8,restricted.Length);
        foreach(var (definition,room,monster) in restricted)
        {
            Check.True(drops.RestrictsItems(monster));
            var current=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,184,[definition.Id],definition)
                {RunId=Guid.Parse("e1b176cd-f51d-4209-b69c-3a5d16d276b9"),Room=room,ActorFirst=402};
            ushort sourceActor=checked((ushort)(LocalDungeonNavigation.ActorBase(current)+room.Monsters.IndexOf(monster)));
            for(uint seed=0;seed<64;seed++)Check.True(drops.Roll(current with {Seed=seed},sourceActor,monster).IsEmpty);
        }
        var paid=new LocalDungeonPaidCardRewardCatalog(resources,items);paid.Prepare(definitions);
        LocalDungeonPaidCardRewardCatalogTests.ActualChallengeResources(resources,items,definitions,paid);
        GhentActual(resources,catalog,drops,paid);
        MemoryLandActual(resources,catalog,drops,paid);
        FarmingChallengeActual(resources,items,catalog,drops,paid);
        File.WriteAllText(Path.Combine(Program.Work,"mainline-coverage.json"),JsonSerializer.Serialize(new
        {
            Dungeons=definitions.Select(d=>d.Id).Distinct().Order(),Mazes=definitions.Select(d=>(d.Id,d.MazeIndex)).Distinct().Count(),QualifiedDefinitions=definitions.Length,
            Rooms=definitions.GroupBy(d=>(d.Id,d.MazeIndex)).Sum(g=>g.First().Rooms.Length),Levels=drops.PreparedLevels,Issues=catalog.UnavailableMainlineMazes,
            UnsupportedQuests=quests.All.Where(q=>q.UnsupportedReason is not null).Select(q=>new{q.Id,q.UnsupportedReason}),
            ClientUI="NOT_OBSERVED"
        },new JsonSerializerOptions{WriteIndented=true}));
        return Task.CompletedTask;
    }

    private static void AssertOrdinaryBossDrops(LocalDungeonDropCatalog drops,LocalDungeonPvFRewardCatalog pvfRewards,IEnumerable<LocalDungeonDefinition> definitions)
    {
        var selected=definitions.Where(definition=>definition.UsesOrdinaryRewards
            &&definition.Id is 100000002 or 100000176 or 100000177 or 100000178 or 100000179 or 100000180 or 100000181).ToArray();
        Check.Equal(10,selected.Length);
        foreach(var definition in selected)
        {
            var room=definition.Rooms.Single(row=>row.X==definition.BossX&&row.Y==definition.BossY);
            var bosses=room.Monsters.Where(monster=>monster.Type==3&&!monster.Dummy).ToArray();
            Check.True(bosses.Length>0,"Prepared ordinary dungeon has no live Boss: "+definition.Id);
            foreach(var boss in bosses)
            {
                int index=Array.IndexOf(room.Monsters.ToArray(),boss);
                bool found=false;
                for(uint seed=0;seed<128&&!found;seed++)
                {
                    var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,183,
                        [definition.Id],definition,seed){RunId=Guid.NewGuid(),ActorFirst=402,Room=room};
                    var actor=checked((ushort)(LocalDungeonNavigation.ActorBase(run)+index));
                    found=!drops.Roll(run,actor,boss).IsEmpty;
                }
                Check.True(found,"Prepared ordinary Boss has no PVF ground reward path: "+definition.Id+"/"+boss.Code);
                uint material=definition.Id switch
                {
                    100000002=>10313056,
                    100000176 or 100000177=>10313057,
                    100000178 or 100000179 or 100000180 or 100000181=>10313058,
                    _=>throw new InvalidDataException("Unexpected farming material dungeon")
                };
                var pvfDefinition=definition with {Difficulty=definition.SelectableDifficulties.First()};
                bool foundPvfMaterial=false;
                for(uint seed=0;seed<128&&!foundPvfMaterial;seed++)
                {
                    var deterministic=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,183,
                        [definition.Id],pvfDefinition,seed){RunId=Guid.NewGuid(),ActorFirst=402,Room=room};
                    var pvfActor=checked((ushort)(LocalDungeonNavigation.ActorBase(deterministic)+index));
                    foundPvfMaterial=pvfRewards.Roll(deterministic,pvfActor,boss)
                        .Any(reward=>reward.PvfDungeonReward&&reward.Template?.TemplateId==material&&reward.StackCount>0);
                }
                Check.True(foundPvfMaterial,"PVF material row is not reachable for ordinary Boss: "+definition.Id+"/"+boss.Code);
            }
        }
    }
}
