using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class BladeStoryQuestTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Blade story guide requires the correct region boss and a recorded prologue",Guide);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Blade story actual PVF prologue guides and 12463 awakening layers",Actual);
    }
    private static LocalCharacter Blade(params ushort[] cleared)
    {
        var c=TownRouteCatalogTests.Character(50,cleared) with {Job=11};
        return c with {Gameplay=c.Gameplay with {Initialized=true,Progression=c.Gameplay.Progression with {GrowType=5}}};
    }
    private static Task Guide()
    {
        const string text="""
            [grade]
            `[episode]`
            [npc index]
            100000824
            [complete npc index]
            -1
            [job]
            `[at swordman]`
            [grow type]
            5
            [level]
            17 10000
            [type]
            `[hunt monster]`
            [sub type]
            -1
            [int data]
            -2 320 -1 -3 1
            [/int data]
            [reward type]
            `[item]`
            [reward int data]
            490022958 1
            [/reward int data]
            [pre required quest]
            12461
            [/pre required quest]
            [relation quest]
            12444
            """;
        var guide=LocalQuestCatalog.Parse(12443,text);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(12443,text.Replace("320","321")));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(12443,text.Replace("-3 1","-1 1")));
        var catalog=new LocalGameplayRulesTests.QuestCatalog(guide,guide with {Id=12461});
        var c=Blade(12461);
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,c.Id,c.Revision,[]);
        Check.True(LocalQuestsRules.AcceptanceIssue(Blade(),guide,catalog) is not null);
        Check.True(LocalQuestsRules.AcceptanceIssue(c with {Job=0},guide,catalog) is not null);
        var active=LocalQuestsRules.Accept(c,assets,guide,catalog);
        LocalCharacter Kill(LocalCharacter actor,int dungeon,bool boss)=>LocalQuestsRules.AdvanceDungeon(actor,assets,
            new("dungeon-death:blade",dungeon,LocalQuestDungeonEventKind.MonsterKilled,109012357,Difficulty:4){Boss=boss},catalog);
        Check.Equal(active,Kill(active,400001451,true));
        Check.Equal(active,Kill(active,400001401,false));
        var done=Kill(active,400001450,true);
        Check.True(done.Gameplay.Quests.Active[12443].Remaining is [0]);
        Check.Equal(done,Kill(done,400001450,true));
        Check.Equal(new LocalQuestItemRequirement(490022958,1),LocalQuestsRules.Rewards(done,guide).Single());
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var dungeons=new LocalDungeonCatalog(resources,quests);
        var routes=new LocalTownRoutes(resources);routes.Prepare();
        var actor=Blade() with {Town=130,Area=0};
        foreach(var saved in new[]{actor,Blade(12454) with {Town=131,Area=2},Blade(12454,12461) with {Town=132,Area=1}})
        {
            Check.True(routes.AllowsPosition(saved,LocalTownRules.Point(saved)));
            Check.True(routes.RoomEntry(saved) is null,"Keep the existing Blade town on login");
        }
        Check.True(routes.RoomEntry(actor with {Town=38,Area=0}) is {Town:38,Area:1});
        var profile=new LocalAssetsSnapshot(Guid.NewGuid(),1,actor.Id,actor.Revision,[]);
        var definitions=dungeons.PreparedDefinitions();
        for(ushort id=12450;id<=12461;id++)
        {
            var quest=quests.Get(id)!;
            Check.True(quest is {UnsupportedReason:null,Job:11,Grow:5,Grade:"epic"},$"Missing Blade prologue {id}");
            ushort town=id<=12454?(ushort)130:(ushort)131;
            if(actor.Town!=town)
            {
                Check.True(routes.AllowsTransition(actor,new(actor.Town,0,100,200,5),new(town,0,100,200,5)));
                actor=actor with {Town=town};
            }
            actor=LocalQuestsRules.Accept(actor,profile,quest,quests);
            if(id==12451)
            {
                var away=LocalQuestsRules.Trigger(actor with {Town=38},profile,quest,0x10,0,quests,hasExplicitTrigger:true);
                Check.True(!away.Gameplay.Quests.Active[id].NpcMet);
                actor=LocalQuestsRules.Trigger(actor,profile,quest,0x10,0,quests,hasExplicitTrigger:true);
                Check.True(actor.Gameplay.Quests.Active[id] is {NpcMet:true,Remaining:[0]});
            }
            else
            {
                int gate=id<=12454?199:200;
                Check.Equal((int?)gate,routes.DungeonGate(town,2));
                var maze=definitions.SingleOrDefault(d=>d.QuestConnections.Contains(id))
                    ??throw new InvalidDataException($"Missing Blade maze {id}");
                Check.True(maze.Rooms.Any(r=>LocalDungeonCombatRules.QuestRoomMaps(maze,r).Contains((uint)quest.Data[0])));
                Check.True(dungeons.AvailableForCharacter(gate,actor).Contains(maze.Id));
                actor=LocalQuestsRules.AdvanceDungeon(actor,profile,new($"blade-prologue-{id}",(int)maze.Id,
                    LocalQuestDungeonEventKind.RoomCleared,MapId:(uint)quest.Data[0]),quests);
                Check.True(actor.Gameplay.Quests.Active[id].Remaining is [0]);
            }
            actor=LocalQuestsRules.MarkCompleted(actor,quest);
        }
        Check.True(routes.AllowsTransition(actor,new(131,0,100,200,5),new(132,0,100,200,5)));
        actor=actor with {Town=132};
        var worlds=resources.ReadIndex("worldmap",1048576);
        for(ushort id=12443;id<=12445;id++)
        {
            var guide=quests.Get(id)!;
            Check.True(guide is {UnsupportedReason:null,Job:11,Grow:5,Kind:LocalQuestKind.HuntMonster,Data:[-1,-1,-3,1]});
            int gate=320+id-12443;
            var selectors=LocalDungeonCatalog.ParseSkySelector(resources.ReadText(worlds.Entries[gate],1048576));
            Check.True(guide.DestinationDungeons.SequenceEqual(selectors.Select(s=>(int)s.Dungeon)));
            Check.Equal((int?)gate,routes.DungeonGate(132,(ushort)(gate-318)));
            Check.True(dungeons.AvailableForCharacter(gate,Blade()).IsEmpty);
            Check.True(dungeons.AvailableForCharacter(gate,actor with {Job=0}).IsEmpty);
            Check.True(!routes.AllowsPosition(actor with {Job=0},new(132,0,100,200,5)));
            actor=LocalQuestsRules.Accept(actor,profile,guide,quests);
            foreach(var row in selectors)
            {
                var area=dungeons.GetForCharacter(gate,row.Dungeon,actor,id,[id])
                    ??throw new InvalidDataException($"Missing Blade area {row.Dungeon}");
                Check.Equal((byte)1,area.PartyLimit);
                var boss=area.Rooms.Single(r=>area.IsBossRoom(r)).Monsters.First(m=>m.Type==3&&!m.Dummy);
                actor=LocalQuestsRules.AdvanceDungeon(actor,profile,new($"blade-boss-{row.Dungeon}",(int)area.Id,
                    LocalQuestDungeonEventKind.MonsterKilled,(int)boss.Code){Boss=true},quests);
            }
            Check.True(actor.Gameplay.Quests.Active[id].Remaining is [0]);
            Check.Equal(1,actor.Gameplay.Quests.Active[id].Receipts.Count);
            actor=LocalQuestsRules.MarkCompleted(actor,guide);
        }
        Check.True(LocalQuestsRules.AcceptanceIssue(actor,quests.Get(12446)!,quests) is null);
        var exit=quests.Get(12446)!;
        actor=LocalQuestsRules.Accept(actor,profile,exit,quests);
        actor=LocalQuestsRules.Trigger(actor,profile,exit,0x20,0,quests,hasExplicitTrigger:true);
        Check.True(actor.Gameplay.Quests.Active[12446] is {NpcMet:true,Remaining:[0]});
        Check.True(LocalQuestsRules.AcceptanceIssue(Blade(3356),quests.Get(12462)!,quests) is null);
        var awakening=quests.Get(12463)!;
        Check.True(awakening is {AwakeningAward.Stage:1,AdvancementChain:2,Job:11,Grow:5});
        Check.True(LocalQuestsRules.AcceptanceIssue(Blade(3356),awakening,quests) is not null);
        Check.True(LocalQuestsRules.AcceptanceIssue(Blade(3356,12461,12462),awakening,quests) is not null);
        var c=Blade(3356,12461);
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,c.Id,c.Revision,[]);
        var active=LocalQuestsRules.Accept(c,assets,awakening,quests);
        var d=dungeons.GetForCharacter(7,7123,active,12463,[12463])??throw new InvalidDataException("No 12463 maze");
        Check.True(d.QuestConnections.SetEquals([12463])&&d.Rooms.Any(r=>r is {MapId:100003210,CinematicLayer.MapId:53663}));
        Check.True(d.Rooms.Any(r=>r.MapId==53545)&&d.Rooms.Any(r=>r.MapId==53546&&d.IsBossRoom(r)));
        var ready=LocalQuestsRules.AdvanceDungeon(active,assets,new("blade-room",7123,LocalQuestDungeonEventKind.RoomCleared,MapId:53546),quests);
        Check.True(ready.Gameplay.Quests.Active[12463].Remaining is [0]);
        Check.Equal((byte)0x15,LocalQuestsRules.MarkCompleted(ready,awakening).Gameplay.Progression.GrowType);
        return Task.CompletedTask;
    }
}
