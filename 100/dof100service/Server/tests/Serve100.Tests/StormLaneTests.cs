using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class StormLaneTests
{
    internal const string Dungeon="""
        [minimum required level]
        96
        [basis level]
        135
        [gold control basis level]
        98
        [designate dungeon difficulty]
        4
        [difficulty]
        4
        [dungeon mode script]
        `battleship`
        [storm lane dungeon]
        [difficulty dropitem list]
        [item info]
        10312874 10312876
        [/difficulty dropitem list]
        [use fatigue only start dungeon]
        8
        [/use fatigue only start dungeon]
        [maze info]
        [size]
        3 1
        [greed]
        `BBFFEE`
        [map specification]
        `map` 0 0 1 `map` 1 0 2 `boss` 2 0 3
        [/map specification]
        [start map]
        0 0
        [/start map]
        [boss map]
        2 0
        [/boss map]
        """;
    internal const string Cleanup="""
        [TRIGGER]
        [CHECK TIME]
        500
        [WHICH]
        [MONSTER]
        [CHECKUP]
        [IS INDEX]
        107000911 61150 61192 69037 109010780 70034 251 17 61143 61770 61750 61128
        [/IS INDEX]
        [/CHECKUP]
        [CHECKED NO]
        [=]
        0
        [DO BEHAVIOR]
        [ME]
        0
        [/TRIGGER]
        [BEHAVIOR]
        [TRIGGER]
        1
        [ON]
        [/BEHAVIOR]
        [TRIGGER]
        [ENABLE]
        [OFF]
        [WHICH]
        [MONSTER]
        [CHECKUP]
        [IS TEAM]
        [MONSTER TEAM]
        [/IS TEAM]
        [/CHECKUP]
        [DO BEHAVIOR]
        [CHECKUP OBJECT]
        1
        [/TRIGGER]
        [BEHAVIOR]
        [DESTROY]
        [TRIGGER]
        1
        [OFF]
        [/BEHAVIOR]
        """;
    internal static string World=>"[dungeon]\n"+string.Join('\n',LocalStormLaneRules.AllIds.Select(id=>$"{id} [is clear quest] 12172"))+"\n[/dungeon]";
    internal static string Routes=>"[dungeon info]\n"+string.Join(' ',LocalStormLaneRules.NormalIds.Select(id=>$"4 {id}"))
        +"\n[/dungeon info]\n[hidden dungeon info]\n"+string.Join(' ',Enumerable.Range(100000139,12).Select(id=>$"4 {id}"))
        +"\n[/hidden dungeon info]\n[hidden dungeon rate]\n10\n[recently enter dungeon count]\n7";
    internal static string Map(uint id)=>id switch
    {
        1=>"[monster]\n1 1 -1 1 1 0 1 1 `[fixed]` `[normal]`\n[/monster]",
        2=>"[basic action]\n`Action/Dummy_Boss_Kill.act`\n[monster]\n2 1 0 1 1 0 1 1 `[fixed]` `[normal]` 107000911 1 0 1 1 0 1 1 `[fixed]` `[dummy]` `[boss]`\n[/monster]",
        _=>"[monster]\n3 1 0 1 1 0 1 1 `[fixed]` `[boss]`\n[/monster]"
    };
    internal static string ReadDungeon(uint id,string ordinary=Dungeon)=>!LocalStormLaneRules.Hidden(id)?ordinary:
        Dungeon.Replace("3 1","6 1",StringComparison.Ordinal).Replace("`BBFFEE`","`BBFFFFFFFFEE`",StringComparison.Ordinal)
            .Replace("`map` 0 0 1 `map` 1 0 2 `boss` 2 0 3",$"`map` 0 0 1 `map` 1 0 4 `map` 2 0 {100000447+id-100000139} `boss` 3 0 100000218 `map` 4 0 100000219 `map` 5 0 100000220",StringComparison.Ordinal)
            .Replace("[boss map]\n2 0","[boss map]\n3 0",StringComparison.Ordinal);
    internal const string ArrivalSpawns="63035 1 0 381 206 0 1 1 `[fixed]` `[normal]` 63036 1 0 481 196 0 1 1 `[fixed]` `[normal]`"
        +" 63035 1 0 653 198 0 1 1 `[fixed]` `[normal]` 63036 1 0 517 361 0 1 1 `[fixed]` `[normal]`"
        +" 63036 1 0 671 369 0 1 1 `[fixed]` `[normal]` 63035 1 0 440 368 0 1 1 `[fixed]` `[normal]`"
        +" 109010261 1 0 504 275 0 1 1 `[fixed]` `[boss]`";
    internal static string ReadMap(uint id)=>id switch
    {
        >=100000447 and <=100000458=>Map(2),
        100000218=>"[passive object]\n109051345 90 202 0\n[/passive object]\n[monster]\n"+ArrivalSpawns+"\n[/monster]",
        100000219 or 100000220=>"[passive object]\n109051345 90 202 0\n[/passive object]",
        4=>Map(1),_=>Map(id)
    };
    internal static string StormText(string path)=>path.EndsWith(".mob",StringComparison.Ordinal)
        ?"[etc action]\n`Action/Incomming.act` `Action/Incomming_1.act`\n[/etc action]"
        :path.EndsWith("incomming_1.act",StringComparison.Ordinal)
        ?"[TRIGGER]\n[ON SET ACTION]\n[/TRIGGER]\n[TRIGGER]\n[FRAME] 3 3\n[/TRIGGER]\n[TRIGGER]\n"
            +"[FRAME] 2 2 [WHICH] [ALL MONSTER TEAM] [CHECKUP] [DISTANCE] [>=] 10 [IS NOT INDEX] 109010261 [/IS NOT INDEX] [/CHECKUP] [DO BEHAVIOR] [CHECKUP OBJECT] 2 [DO BEHAVIOR] [ME] 3\n[/TRIGGER]\n"
            +"[BEHAVIOR]\n[/BEHAVIOR]\n[BEHAVIOR]\n[TRIGGER]\n[PROC] 1 [ON]\n[TRIGGER]\n[PROC] 14 [ON]\n[/BEHAVIOR]\n[BEHAVIOR]\n[SET HP] 0\n[/BEHAVIOR]\n[BEHAVIOR]\n[/BEHAVIOR]"
        :"[TRIGGER]\n[ON SET ACTION]\n[/TRIGGER]\n[TRIGGER]\n[WHICH] [PLAYER]\n[/TRIGGER]\n"
            +string.Join('\n',new[]{(X:2,Y:0,N:2),(X:3,Y:0,N:3),(X:2,Y:1,N:4)}.Select(cell=>$"[TRIGGER]\n[LIMIT] 1 [IS GRID] {cell.X} {cell.Y} [/IS GRID] [DO BEHAVIOR] [ME] {cell.N}\n[/TRIGGER]"))
            +"\n[BEHAVIOR]\n[/BEHAVIOR]\n[BEHAVIOR]\n[/BEHAVIOR]\n"
            +string.Join('\n',new[]{(X:2,Y:0),(X:3,Y:0),(X:2,Y:1)}.Select(cell=>$"[BEHAVIOR]\n[SET MINIMAP ICON] {cell.X} {cell.Y} [IMAGE] `Interface2/minimap/dungeon/TerritoryCombat.img` 22 [SET MINIMAP ICON] 4 1 [NONE] [SET MINIMAP ICON] 4 0 [NONE] [SET MINIMAP ICON] 5 0 [NONE]\n[/BEHAVIOR]"));
    internal static LocalDungeonCatalog Catalog(string? routes=null)=>LocalDungeonCatalog.ParseStormLaneResources(World,routes??Routes,id=>ReadDungeon(id),ReadMap,_=>true,_=>Cleanup,StormText);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Storm Lane fixed difficulty route resources reject incomplete lists and changed ACT qualification",Resources);
        yield return("Storm Lane admission history fatigue cleanup movement clear and claims share durable rollback replay contracts",LocalDungeonSettlementTests.StormLaneTransactions);
        yield return("Storm Lane attributed dummy death commits zero rewards and preserves deferred cleanup rollback replay and movement",LocalDungeonSettlementTests.StormLaneAttributedCleanup);
        yield return("Storm Lane assisted kill retains one iolite beside ordinary gold and replays the same ground objects",LocalDungeonSettlementTests.StormLaneAssistedOre);
        yield return("Storm Lane actual TCP deferred dummy cleanup permits C45 and native boss settlement",LocalDungeonSettlementTests.StormLaneTcp);
        yield return("Storm Lane hidden Prion arrival cleanup and fourth-room settlement preserve rollback replay and cold proof",LocalDungeonSettlementTests.StormLaneHiddenTransactions);
        yield return("Storm Lane hidden actual TCP Prion arrival clear result cards and return complete without tail maps",LocalDungeonSettlementTests.StormLaneHiddenTcp);
        yield return("Storm Lane TCP C72 and C42 collect an unclaimed free card once on exit",LocalDungeonSettlementTests.StormLaneExitCardTcp);
        yield return("Storm Lane gold limit retries the frozen card every five seconds until space opens",LocalDungeonSettlementTests.StormLaneFullWalletTimeout);
        yield return("Storm Lane full bag TCP mails equipment once on C71 C42 C72 retry selection and town exits",LocalDungeonSettlementTests.StormLaneFullBagTcp);
        yield return("Storm Lane blocked award TCP C42 and both C72 town options remain available after a rejected retry",LocalDungeonSettlementTests.StormLaneBlockedExitTcp);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual Storm Lane prepares all144 routes75 native maps and fixed-difficulty reward bindings",Actual);
        yield return("Actual Storm Lane 12196 navigation at levels 96 and 100 persists and opens the next episode",Navigation);
    }
    private static async Task Navigation()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(pvf);
        ushort[] chain=[12122,12196,12168,12169,12170,12171,12172];
        quests.Prepare(chain);
        for(int i=1;i<chain.Length;i++)
        {
            var row=quests.Get(chain[i])!;
            Check.True(row.UnsupportedReason is null,row.UnsupportedReason??"");
            Check.True(row.Required.Any(group=>group.SequenceEqual(new[]{chain[i-1]})));
        }
        var q=quests.Get(12196)!;Check.Equal(LocalQuestKind.StormLaneNavigation,q.Kind);
        var f=await QuestCinematicTests.Fixture.Create("storm-navigation",catalog:quests);
        var actor=f.Account.Selected! with {Level=100};
        Check.True(LocalQuestsRules.AcceptanceIssue(actor,q,quests) is not null);
        var flags=actor.Gameplay.Quests with {Cleared=actor.Gameplay.Quests.Cleared.Add(12122,1)};
        actor=actor with {Gameplay=actor.Gameplay with {Quests=flags}};
        Check.True(LocalQuestsRules.AcceptanceIssue(actor with {Level=95},q,quests) is not null);
        Check.True(LocalQuestsRules.AcceptanceIssue(actor with {Level=96},q,quests) is null);
        await f.Save(actor);
        await f.Apply(new LocalQuestAcceptCommand(12196),LocalGameplayStatus.Accepted);
        await f.Reject(new LocalQuestCompleteCommand(12196));
        var callback=new LocalQuestTriggerCommand(12196,0,0);
        await f.Reject(callback);
        await f.Position(76,0,100,100);
        await f.Reject(callback with {Increment=1});
        await f.Apply(callback,LocalGameplayStatus.Progressed);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(0u,LocalQuestsRules.Remaining(f.Account.Selected!,f.Assets,q,quests));
        await f.Apply(new LocalQuestCompleteCommand(12196),LocalGameplayStatus.Completed);
        foreach(ushort id in new ushort[]{12168,12169,12170})
        {
            await f.Apply(new LocalQuestAcceptCommand(id),LocalGameplayStatus.Accepted);
            await f.Apply(new LocalQuestTriggerCommand(id,0,0),LocalGameplayStatus.Progressed);
            await f.Apply(new LocalQuestCompleteCommand(id),LocalGameplayStatus.Completed);
        }
        await f.Apply(new LocalQuestAcceptCommand(12171),LocalGameplayStatus.Accepted);
        await f.Reject(new LocalQuestCompleteCommand(12171));
        await f.Reject(new LocalQuestAcceptCommand(12172));
        Check.True(!LocalStormLaneRules.Allowed(f.Account.Selected!));
    }
    private static Task Resources()
    {
        var catalog=Catalog();var definitions=catalog.PreparedDefinitions();Check.Equal(144,definitions.Length);
        Check.Throws<InvalidDataException>(()=>Catalog(Routes.Replace("\n10\n","\n101\n",StringComparison.Ordinal)));
        foreach(var d in definitions.Where(d=>!LocalStormLaneRules.Hidden(d.Id)))
        {
            Check.Equal((byte)4,d.Difficulty);Check.Equal((ushort)8,d.EntryFatigueCost);Check.Equal((ushort)0,d.RoomFatigueCost);
            Check.True(d.DifficultyDropItems[4].SequenceEqual(new uint[]{10312874,10312876}));
            Check.True(d.DifficultyDropItems.Take(4).All(row=>row.IsEmpty));Check.Equal((byte)134,d.Start.Monsters[0].Level);
            Check.True(d.Rooms[1].StormCleanup!.Prerequisites.SequenceEqual(new byte[]{0}));
            var wire=new LocalDungeonWireRun(d.Id,0,d.BossX,d.BossY,0,0,1,123,[]){Difficulty=d.Difficulty};
            Check.Equal((byte)4,LocalDungeonPackets.Info(wire)[4]);
        }
        foreach(var (routes,dungeon,cleanup) in new[]{(Routes.Replace("4 100000003","3 100000003",StringComparison.Ordinal),Dungeon,Cleanup),
            (Routes.Replace("\n7","\n8",StringComparison.Ordinal),Dungeon,Cleanup),(Routes,Dungeon.Replace("`battleship`","`other`",StringComparison.Ordinal),Cleanup),
            (Routes,Dungeon,Cleanup.Replace("[CHECK TIME]\n500","[CHECK TIME]\n0",StringComparison.Ordinal))})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildStormLane(World,routes,id=>ReadDungeon(id,dungeon),ReadMap,_=>true,_=>cleanup,StormText));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildStormLane(World.Replace("12172","12177",StringComparison.Ordinal),Routes,id=>ReadDungeon(id),ReadMap,_=>true,_=>Cleanup,StormText));
        var empty=LocalDungeonCatalog.BuildStormLane(World,Routes,id=>ReadDungeon(id),
            id=>ReadMap(id).Replace("2 1 0 1 1 0 1 1 `[fixed]` `[normal]` ","",StringComparison.Ordinal),_=>true,_=>Cleanup,StormText);
        Check.True(empty.SelectMany(d=>d.Rooms).Where(room=>room.StormCleanup is not null).All(room=>room.StormCleanup!.Prerequisites.IsEmpty));
        foreach(var d in definitions.Where(d=>LocalStormLaneRules.Hidden(d.Id)))
        {
            Check.Equal(6,d.Rooms.Length);Check.Equal(100000218U,d.Rooms.Single(room=>room.X==d.BossX&&room.Y==d.BossY).MapId);
            Check.True(d.Rooms.Single(room=>room.MapId==100000218).StormArrival!.Targets.SequenceEqual(new byte[]{0,1,2,3,4,5}));
        }
        foreach(var text in new Func<string,string>[] {path=>StormText(path).Replace("[SET HP] 0","[SET HP] 1",StringComparison.Ordinal),
            path=>StormText(path).Replace("[IS GRID] 3 0","[IS GRID] 4 0",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildStormLane(World,Routes,id=>ReadDungeon(id),ReadMap,_=>true,_=>Cleanup,text));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildStormLane(World,Routes,id=>ReadDungeon(id),
            id=>ReadMap(id).Replace("381 206","504 275",StringComparison.Ordinal),_=>true,_=>Cleanup,StormText));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var maps=provider.ReadIndex("map",1048576);var dungeons=provider.ReadIndex("dungeon",1048576);var monsters=provider.ReadIndex("monster",1048576);
        var definitions=LocalDungeonCatalog.BuildStormLane(provider.ReadText("worldmap/airship_public.wdm",1048576),
            provider.ReadText("etc/dungeonetc/stormlane.etc",1048576),id=>provider.ReadText(dungeons.Entries[id],1048576),
            id=>provider.ReadDungeonMapText(maps.Entries[id],1048576),id=>monsters.Entries.ContainsKey(id),
            id=>{string path=maps.Entries[id];return provider.ReadText(path[..(path.LastIndexOf('/')+1)]+"Action/Dummy_Boss_Kill.act",1048576);},path=>provider.ReadText(path,1048576));
        Check.Equal(144,definitions.Length);Check.Equal(75,definitions.SelectMany(d=>d.Rooms).Select(room=>room.MapId).Distinct().Count());
        Check.True(definitions.All(d=>d.StormHiddenRate==10));
        var observed=definitions.Single(d=>d.Id==100000113).Rooms.Single(room=>room.MapId==100000138);
        Check.Equal((byte)2,observed.X);Check.Equal(1,observed.Monsters.Length);
        Check.True(observed.Monsters[0] is {Code:61770,Dummy:true,Type:3});
        Check.Equal((byte)0,observed.StormCleanup!.Index);Check.True(observed.StormCleanup.Prerequisites.IsEmpty);
        Check.Equal(24,definitions.SelectMany(d=>d.Rooms).Where(room=>room.StormCleanup is not null).Select(room=>room.MapId).Distinct().Count());
        Check.Equal(12,definitions.Count(d=>d.Rooms.Any(room=>room.StormArrival is not null)));
        var stuck=definitions.Single(d=>d.Id==100000066).Rooms.Single(r=>r.MapId==100000118);
        Check.True(stuck.Monsters.Single() is {Code:70034,Dummy:true}&&stuck.StormCleanup!.Prerequisites.IsEmpty);
        Check.Equal(132,definitions.Count(d=>!LocalStormLaneRules.Hidden(d.Id)));
        Check.Equal(12,definitions.Count(d=>LocalStormLaneRules.Hidden(d.Id)));
        // The second room of each segment uses a representative monster. The
        // hidden route reaches Prion instead of visiting the second segment.
        var oreCodes=new Dictionary<uint,uint>
        {
            [100000092]=50001,[100000097]=56134,[100000102]=56139,[100000107]=69035,
            [100000112]=109010180,[100000117]=56804,[100000122]=253,[100000127]=50072,
            [100000132]=56113,[100000137]=109010271,[100000142]=109010270,[100000147]=61347,
            [100000218]=109010261
        };
        foreach(var d in definitions)
        {
            LocalMainlineDungeonCatalog.RequireReachable(d);Check.Equal(6,d.Rooms.Length);
            Check.Equal((byte)98,d.StormGoldBasisLevel);Check.Equal((byte)135,d.BasisLevel);
            Check.True(d.Rooms.SelectMany(room=>room.Monsters).All(monster=>monster.Level is 134 or 135));
            Check.True(d.DifficultyDropItems[4].Order().SequenceEqual(new uint[]{10312874,10312876}));
            bool hidden=LocalStormLaneRules.Hidden(d.Id);
            int finalIndex=hidden?3:5;
            Check.True(d.IsBossRoom(d.Rooms[finalIndex]));
            if(hidden)Check.Equal(100000218U,d.Rooms[finalIndex].MapId);
            int ores=0,stones=0;
            for(int position=0;position<=finalIndex;position++)
            {
                var scene=d.Rooms[position];
                bool oreRoom=position==1||position==(hidden?3:4);
                int oreIndex=oreRoom?Array.FindIndex(scene.Monsters.ToArray(),m=>m.Code==oreCodes[scene.MapId]):-1;
                if(oreRoom)Check.True(oreIndex>=0,$"Missing ore monster in {d.Id}/{scene.MapId}");
                for(int index=0;index<scene.Monsters.Length;index++)
                {
                    var mob=scene.Monsters[index];
                    bool boss=position==finalIndex&&mob.Type==3&&!mob.Dummy;
                    var sources=LocalStormLaneRules.MaterialSources(d,scene,index);
                    Check.Equal((index==oreIndex?1:0)+(boss?1:0),sources.Length);
                    if(index==oreIndex)
                    {
                        Check.Equal(10000,sources.Single(s=>s.Item==10312876).Chance);
                        ores++;
                    }
                    if(boss)
                    {
                        Check.Equal(8000,sources.Single(s=>s.Item==10312874).Chance);
                        Check.Equal(hidden?1:0,sources.Count(s=>s.Chance>8000));
                        Check.Equal(hidden?2:1,sources.Count(s=>s.Chance>7999));
                        stones++;
                    }
                }
            }
            Check.Equal(2,ores);Check.Equal(1,stones);
        }
        // Only expand admission to the existing PVF level rows. The probability
        // reader and all roll formulae remain the existing shared implementation.
        // The shared native NPC-table preparation needs an existing NPC-table
        // dungeon alongside Storm Lane, as in the production catalog.
        var aics=provider.ReadIndex("aicharacter",1048576);
        var ghent=LocalDungeonCatalog.ParseDefinition(100000002,provider.ReadText(dungeons.Entries[100000002],1048576),
            id=>provider.ReadDungeonMapText(maps.Entries[id],1048576),id=>monsters.Entries.ContainsKey(id),mainline:true,knownAic:id=>aics.Entries.ContainsKey(id))!;
        var items=new LocalPvfItemTemplates(provider);var drops=new LocalDungeonDropCatalog(provider,items);drops.Prepare(definitions.Add(ghent));
        foreach(uint id in new uint[]{10312874,10312876})
        {
            var material=items.Get(id)!;
            Check.Equal(LocalItemKind.Stackable,material.Kind);
            LocalDungeonDropRules.ValidateReward(new(0,material){StackCount=1,PvfDungeonReward=material.PvfGiftItem});
        }
        Check.True(drops.PreparedLevels.SequenceEqual(new byte[]{134,135}));
        var route=definitions.Single(d=>d.Id==100000003);
        foreach(var (map,code,item,chance) in new (uint,uint,uint,double)[]{
            (100000092,50001,10312876,1),(100000097,56134,10312876,1),(100000099,61150,10312874,0.8)})
        {
            var source=route.Rooms.Single(r=>r.MapId==map);
            var actor=source.Monsters.Single(m=>m.Code==code);
            var preview=drops.Preview(route,source,actor);
            Check.Equal(actor.Type==3?0.5445d:0.0825d,preview.GoldChance);
            if(actor.Type==0)
            {
                Check.Equal(1456U,preview.GoldMinimum);Check.Equal(1742U,preview.GoldMaximum);
            }
            else
            {
                Check.Equal(1456U,preview.GoldMinimum);Check.Equal(11496U,preview.GoldMaximum);
            }
            var row=preview.Items.Single(r=>r.Source=="风暴航路专属材料");
            Check.Equal(item,row.Item);Check.Equal(chance,row.Chance);Check.Equal(1U,row.Maximum);
        }
        foreach(var map in new uint[]{100000107,100000122})
        {
            var d=definitions.First(d=>d.Rooms.Any(r=>r.MapId==map));
            var scene=d.Rooms.Single(r=>r.MapId==map);
            var indices=Enumerable.Range(0,scene.Monsters.Length).Where(i=>scene.Monsters[i].Code==oreCodes[map]).ToArray();
            Check.Equal(2,indices.Length);
            foreach(int index in indices)
            {
                var preview=drops.Preview(d,scene,scene.Monsters[index],index);
                Check.Equal(index==indices[0]?1:0,preview.Items.Count(r=>r.Source=="风暴航路专属材料"&&r.Item==10312876));
            }
        }
        var prion=definitions.Single(d=>d.Id==100000139);
        var last=prion.Rooms[3];
        int prionIndex=last.StormArrival!.Boss;
        var materials=drops.Preview(prion,last,last.Monsters[prionIndex],prionIndex).Items
            .Where(r=>r.Source=="风暴航路专属材料").ToArray();
        Check.Equal(2,materials.Length);
        Check.Equal(1d,materials.Single(r=>r.Item==10312876).Chance);
        Check.Equal(0.8d,materials.Single(r=>r.Item==10312874).Chance);
        Check.True(materials.All(r=>r.Maximum==1));
        var paid=new LocalDungeonPaidCardRewardCatalog(provider,items);Check.True(paid.Prepare(definitions)>0);
        var cards=new LocalDungeonCardRewardCatalog(provider);cards.Prepare();
        var definition=definitions[0];var room=definition.Start;
        var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,182,[definition.Id],definition,77)
            {RunId=Guid.NewGuid(),Room=room,RewardLevel=100,DungeonCleared=true};
        var enemies=route.Rooms.SelectMany(r=>r.Monsters).Where(m=>!m.Dummy&&m.BlocksRoom).ToArray();
        Check.Equal(39,enemies.Count(m=>m.Type==0));Check.Equal(1,enemies.Count(m=>m.Type==3));
        uint weight=(uint)enemies.Sum(m=>m.Type==3?4:1);
        Check.Equal(43U,weight);Check.Equal(16180U,paid.Price(route.BasisLevel));
        var cleared=run with {Definition=route,Room=route.Rooms.Single(route.IsBossRoom),RunId=Guid.Parse("fa66fedb-60d8-4519-be82-06de4accd174")};
        foreach(var (rank,amount) in new (byte,uint)[]{(0,11996U),(99,17274U)})
        {
            var expected=Enumerable.Range(91,19).Select(p=>amount*(uint)p/100).ToHashSet();
            var amounts=Enumerable.Range(1,512).Select(seed=>cards.Plan(cleared with {Seed=(uint)seed},weight,rank).Gold).ToHashSet();
            Check.True(expected.SetEquals(amounts));
        }
        _=paid.Plan(cleared,weight);
        foreach(byte level in new byte[]{134,135})
        {
            var match=definitions.SelectMany(d=>d.Rooms.Select(r=>(Dungeon:d,Room:r))).First(row=>row.Room.Monsters.Any(m=>m.Level==level&&!m.Dummy));
            var sample=run with {Definition=match.Dungeon,Room=match.Room};int index=match.Room.Monsters.Select((m,i)=>(m,i)).First(row=>row.m.Level==level&&!row.m.Dummy).i;
            ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(sample)+index));
            Check.True(drops.Roll(sample,actor,match.Room.Monsters[index]).SequenceEqual(drops.Roll(sample,actor,match.Room.Monsters[index])));
        }
        return Task.CompletedTask;
    }
}
