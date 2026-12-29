using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    private static Task StandaloneQuestMazes()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var catalog=new LocalDungeonCatalog(resources,quests);
        foreach(var (id,gate,dungeon,maze,first) in new (ushort,int,uint,byte,uint)[]{
            (6385,155,291100335,0,292105281),(8666,50,5346,0,59926),(8667,50,5346,1,59930),(8668,50,5346,2,59934),
            (12372,191,100000555,0,100001998),(12376,191,100000556,0,100002024),(12377,191,100000557,0,100002028),
            (12378,191,100000558,0,100002032),(12379,191,100000559,0,100002036),
            (6356,153,5409,1,655986),(12430,162,400001383,0,400004000),(12431,162,400001384,0,400004002),
            (12432,162,400001385,0,400004005),(7965,39,9613,2,655533),(7972,21,9616,3,655740),
            (7900,6,42,4,655549),(7996,49,291100317,9,292105262),(7917,5,154,5,655927),(7921,19,102,7,655941),
            (7984,185,10,0,655754)})
        {
            var quest=quests.Get(id)!;
            var actor=TownRouteCatalogTests.Character(100,quest.Required.SelectMany(group=>group).Distinct().ToArray());
            if(id==7984)actor=TownRouteCatalogTests.Character(100,7983,3167);
            actor=actor with {Gameplay=actor.Gameplay with {Initialized=true}};
            var before=catalog.GetForCharacter(gate,dungeon,actor,0,[],0);
            Check.True(before is null||before.QuestConnections.IsEmpty);
            if(id==7984)Check.True(before is {MazeIndex:1,Start.MapId:58597});
            var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,actor.Id,actor.Revision,[]);
            actor=LocalQuestsRules.Accept(actor,assets,quest,quests);
            Check.True(catalog.IsQuestDestination(gate,dungeon,quest),$"Missing destination for {id}");
            Check.True(catalog.AvailableForCharacter(gate,actor).Contains(dungeon),$"Missing gate {gate} for {id}");
            var branch=catalog.GetForCharacter(gate,dungeon,actor,id,[id],0);
            Check.True(branch is not null&&branch.MazeIndex==maze&&branch.Start.MapId==first
                &&branch.QuestConnections.SetEquals([id]),$"Unexpected maze for {id} / {dungeon}");
            Check.True(catalog.GetForCharacter(gate,dungeon,actor,id,[id],4) is null);
            if(quest.DestinationDungeons.IsEmpty)Check.True(!catalog.IsQuestDestination(gate+1,dungeon,quest));
            if(id==6385)Check.Equal((byte)1,branch!.Difficulty);
            if(quest.Kind!=LocalQuestKind.ClearMap)continue;
            var target=branch!.Rooms.Single(branch.IsBossRoom);
            var run=new LocalDungeonState(assets.Owner,1,actor.Id,LocalDungeonPhase.Ready,gate,[dungeon],branch)
                {RunId=Guid.NewGuid(),Room=target};
            LocalQuestsRules.RequireDungeonObjective(quest,run,quests);
            var cleared=LocalDungeonCombatRules.AdvanceRoom(actor,assets,run,target,quests);
            // 目标图是剧情层时，打完外层不算完成，须清掉剧情层。
            if(id is 12431 or 12432||target.CinematicLayer?.MapId==(uint)quest.Data[0])
            {
                if(id is 12431 or 12432)Check.True(LocalWisdomStory.CombatLayer(branch,target));
                Check.Equal(1U,cleared.Gameplay.Quests.Active[id].Remaining.Single());
                var layer=target.CinematicLayer!;
                Check.Equal((uint)quest.Data[0],layer.MapId);
                cleared=LocalDungeonCombatRules.AdvanceRoom(cleared,assets,run with {Room=layer},layer,quests);
            }
            Check.Equal(0U,cleared.Gameplay.Quests.Active[id].Remaining.Single());
            var after=catalog.GetForCharacter(gate,dungeon,cleared,id,[id],0);
            Check.True(after is null||after.QuestConnections.IsEmpty,$"Reopened completed objective {id}");
        }
        return Task.CompletedTask;
    }
}
