using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    private static Task SoldorosEpisode()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);
        quests.Prepare(Enumerable.Range(6061,6).Concat(Enumerable.Range(6330,23)).Append(6381).Select(i=>(ushort)i));
        var towns=new LocalTownRoutes(resources);
        var catalog=LocalMainlineDungeonCatalog.Prepare(resources,quests,[]);
        Check.Equal(156,towns.DungeonGate(75,0)??-1);
        Check.Equal(153,towns.DungeonGate(68,2)??-1);
        Check.Equal(4,catalog.Definitions.Count(d=>d.Id==100000004));
        for(ushort id=6062;id<=6065;id++)
        {
            var actor=Actor(id) with {Town=75,Area=0,X=524,Y=238};
            Check.True(towns.AllowsPosition(actor,LocalTownRules.Point(actor)));
            Check.True(catalog.Available(156,actor).Contains(100000004u));
            Check.True(!catalog.Available(153,actor).Contains(100000004u));
            Check.True(!catalog.Available(156,actor with {Level=94}).Contains(100000004u));
            Check.True(!catalog.Available(156,Actor(id,prerequisite:false)).Contains(100000004u));
            Check.True(!catalog.Available(156,Actor(id,hash:"stale")).Contains(100000004u));
            Check.True(catalog.Get(156,100000004,actor,id,[id],1) is null);
            var dungeon=catalog.Get(156,100000004,actor,id,[id],0)??throw new InvalidDataException("Missing Soldoros episode maze");
            Check.Equal((byte)(id-6062),dungeon.MazeIndex);
            Check.Equal((uint)(100000151+id-6062),dungeon.Start.MapId);
            var owner=Guid.NewGuid();var assets=new LocalAssetsSnapshot(owner,1,actor.Id,actor.Revision,[]);
            var run=new LocalDungeonState(owner,1,actor.Id,LocalDungeonPhase.Ready,156,[100000004],dungeon)
                {Room=dungeon.Start,RunId=Guid.NewGuid()};
            var advanced=LocalDungeonCombatRules.AdvanceRoom(actor,assets,run,dungeon.Start,quests);
            Check.Equal(1u,actor.Gameplay.Quests.Active[id].Remaining[0]);
            Check.Equal(0u,advanced.Gameplay.Quests.Active[id].Remaining[0]);
            Check.Equal(1,LocalDungeonCombatRules.AdvanceRoom(advanced,assets,run,dungeon.Start,quests).Gameplay.Quests.Active[id].Receipts.Count);
            if(id<6065)
            {
                var next=quests.Get((ushort)(id+1))!;
                var clearedRun=run with {DungeonCleared=true,ClearedRooms=run.ClearedRooms.Add((0,0))};
                var ready=actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with
                    {Active=actor.Gameplay.Quests.Active.Remove(id),Cleared=actor.Gameplay.Quests.Cleared.Add(id,1)}}};
                Check.True(!LocalQuestsRules.IsSoldorosFollowup(advanced,next,clearedRun));
                Check.True(!LocalQuestsRules.IsSoldorosFollowup(ready,next,run));
                Check.True(!LocalQuestsRules.IsSoldorosFollowup(ready,next,clearedRun with {Gate=153}));
                Check.True(LocalQuestsRules.IsSoldorosFollowup(ready,next,clearedRun));
                var accepted=LocalQuestsRules.Accept(ready,assets,next,quests,advanceTownRange:false);
                Check.Equal(1u,accepted.Gameplay.Quests.Active[next.Id].Remaining[0]);
                Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonObjective(next,clearedRun,quests));
            }
        }
        var memorial=new LocalTownPoint(68,1,1507,275,5);var gate=new LocalTownPoint(68,2,1,190,5);
        var cleared=TownRouteCatalogTests.Character(100,6335,6338) with {Town=68,Area=1};
        Check.True(!towns.AllowsPosition(TownRouteCatalogTests.Character(100),memorial));
        Check.True(towns.AllowsPosition(cleared,memorial));
        Check.True(!towns.AllowsTransition(TownRouteCatalogTests.Character(100,6335),memorial,gate));
        Check.True(towns.AllowsTransition(cleared,memorial,gate));
        foreach(var (id,dungeon) in new (ushort,uint)[]{(6332,5406),(6334,5407),(6339,5408),(6340,5409),(6341,5410),(6342,5410),
            (6343,5433),(6344,5432),(6345,5435),(6346,5434),(6347,5431),(6348,5430),(6350,5434)})
        {
            var task=quests.Get(id)!;var actor=Actor(id);
            var branch=catalog.Get(id<6335?39:153,dungeon,actor,id,[id],0);
            Check.True(branch is not null&&branch.Rooms.Any(room=>room.MapId==task.Data.Single()),"Missing Elting Memorial quest "+id);
        }
        return Task.CompletedTask;

        LocalCharacter Actor(ushort id,bool prerequisite=true,string? hash=null)
        {
            var q=quests.Get(id)!;
            // 6343 follows the interleaved task 6381, not the previous numeric ID.
            var actor=TownRouteCatalogTests.Character(100,prerequisite?q.Required.Single().ToArray():[]);
            return actor with {Gameplay=actor.Gameplay with {Initialized=true,Quests=actor.Gameplay.Quests with
                {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(id,new(hash??q.Hash,[1],ImmutableHashSet<string>.Empty))}}};
        }
    }
}
