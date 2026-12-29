using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class QuestOfferTests
{
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Quest offers actual PVF: third awakening entry, Albert lesson and ended side conversations",Offers);
        yield return("Quest offers actual PVF: nine Operation Hope missions finish from room evidence",Hope);
    }
    private static PvfResourceProvider Pvf()=>new(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
    private static LocalCharacter Actor(byte level,byte grow,params ushort[] cleared)
    {
        var c=TownRouteCatalogTests.Character(level,cleared) with {Job=0};
        return c with {Gameplay=c.Gameplay with {Initialized=true,Progression=c.Gameplay.Progression with {GrowType=grow}}};
    }
    private static LocalCharacter Clear(LocalCharacter c,ushort id)=>c with {Gameplay=c.Gameplay with
        {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.SetItem(id,1)}}};

    private static Task Offers()
    {
        using var pvf=Pvf();var quests=new LocalQuestCatalog(pvf);quests.Prepare([355,2674,3145,3148,3156,4873,4875,6413,6420,12301,12313]);
        bool Open(LocalCharacter c,ushort id)=>LocalQuestsRules.AcceptanceIssue(c,quests.Get(id)!,quests) is null;
        var scroll=Actor(100,0x21);
        // 跳过剧情的二觉角色由 6413 拿卷轴，打完 12301 的另有 12313，两者互斥。
        Check.True(Open(scroll,6413)&&!Open(scroll,12313)&&Open(Clear(scroll,12301),12313));
        Check.True(quests.Get(6413)!.Rewards.Any(r=>r.Template==10313702));
        Check.True(Open(Clear(scroll,6413),6420)&&!Open(Clear(Clear(scroll,12301),6413),12313));

        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);
        var lesson=quests.Get(355)!;Check.True(lesson.UnsupportedReason is null,$"355: {lesson.UnsupportedReason}");
        var student=LocalQuestsRules.Accept(Actor(50,0x11),assets,lesson,quests);
        Check.Equal(1u,LocalQuestsRules.Remaining(student,assets,lesson,quests));
        Check.Equal(0u,LocalQuestsRules.Remaining(Clear(student,2674),assets,lesson,quests));
        Check.True(!Open(Actor(34,0x11),355));

        foreach(ushort id in new ushort[]{4873,4875})
        {
            var quest=quests.Get(id)!;Check.Equal((ushort)3156,quest.HiddenAfter.Single());
            var ready=Actor(30,0x11,quest.Required.SelectMany(g=>g).ToArray());
            Check.True(Open(ready,id));Check.True(!Open(Clear(ready,3156),id));
            var taken=LocalQuestsRules.Accept(ready,assets,quest,quests);
            Check.True(Open(Clear(taken,3156),id));
        }
        return Task.CompletedTask;
    }

    private static Task Hope()
    {
        using var pvf=Pvf();var quests=new LocalQuestCatalog(pvf);
        ushort[] missions=Enumerable.Range(6171,9).Select(n=>(ushort)n).ToArray();quests.Prepare(missions.Append((ushort)6170));
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);
        var actor=Actor(100,0x21,6170);
        foreach(ushort id in missions)
        {
            var q=quests.Get(id)!;Check.True(q.UnsupportedReason is null,$"{id}: {q.UnsupportedReason}");
            Check.Equal(new LocalQuestItemRequirement(10307438,60),q.Rewards.Single());
            Check.True(LocalQuestsRules.AcceptanceIssue(Actor(100,0x21),q,quests) is not null);
            actor=LocalQuestsRules.Accept(actor,assets,q,quests);
        }
        var finished=new HashSet<ushort>();
        foreach(var d in OperationHopeRouteTests.LoadLayouts())
        foreach(var room in d.Rooms.Where(r=>d.Hope!.Cells.ContainsKey(r.MapId)))
        {
            var run=new LocalDungeonState(Guid.NewGuid(),1,actor.Id,LocalDungeonPhase.Ready,77,[8523],d)
                {RunId=Guid.NewGuid(),Room=room,Visited=[(room.X,room.Y)]};
            var after=LocalDungeonCombatRules.AdvanceRoom(actor,assets,run,room,quests);
            bool Done(LocalCharacter c,ushort id)=>c.Gameplay.Quests.Active[id].Remaining.All(n=>n==0);
            foreach(ushort id in missions.Where(id=>Done(after,id)))
            {
                Check.Equal(LocalOperationHope.Mission(d,room),id);finished.Add(id);
                LocalQuestsRules.RequireCompletedDungeonObjective(after,assets,quests.Get(id)!,quests);
            }
            Check.True(ReferenceEquals(after,LocalDungeonCombatRules.AdvanceRoom(after,assets,run,room,quests)));
            foreach(var monster in room.Monsters.Where(m=>!LocalOperationHope.Controller(d,m)))
            {
                var killed=LocalQuestsRules.AdvanceDungeon(actor,assets,new($"dungeon-death:{run.RunId:N}:{monster.Code}",8523,
                    LocalQuestDungeonEventKind.MonsterKilled,(int)monster.Code,Difficulty:d.Difficulty),quests);
                finished.UnionWith(missions.Where(id=>Done(killed,id)));
            }
        }
        Check.True(finished.SetEquals(missions),string.Join(',',missions.Except(finished)));
        return Task.CompletedTask;
    }
}
