using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

// Checks against the server's own Script.pvf; requires Resources:Pvf.
internal static class ReferenceGapResourceTests
{
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual PVF awakening-only skills stay closed to other branches and unawakened characters",AwakeningOnlySkills);
        yield return("Actual PVF adventure quests 7939 and 7940 select their own Mirkwood mazes and clear their target maps",AdventureMazes);
        yield return("Actual PVF quest7917 counts any monster in dungeon154",AnyMonsterQuest);
        yield return("Actual PVF exile tickets restore their own allowance and can be granted",ExileTickets);
    }
    private static PvfResourceProvider Open()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        return new(effective.PvfPath,effective.ClientProfilePath);
    }
    private static Task ExileTickets()
    {
        using var resources=Open();var items=new LocalPvfItemTemplates(resources);
        var tickets=LocalExileCatalog.Load(resources,items)!.Tickets;
        Check.Equal("10318001:Entry 10318002:Boss 10318003:Card 490709258:Card",string.Join(' ',tickets.OrderBy(t=>t.Key).Select(t=>$"{t.Key}:{t.Value}")));
        foreach(uint id in tickets.Keys)
        {
            items.PrepareGm(id);
            Check.Equal<byte?>(4,items.GetGm(id)!.WeeklyDeletionDay);
        }
        return Task.CompletedTask;
    }
    private static Task AwakeningOnlySkills()
    {
        using var resources=Open();var catalog=new LocalSkillCatalog(resources);
        catalog.Prepare(Enumerable.Range(0,16).Select(job=>(byte)job));int found=0;
        for(byte job=0;job<16;job++)for(int id=1;id<1000;id++)
        {
            if(catalog.Get(job,(ushort)id) is not {} skill||!skill.GrowMaximum.IsEmpty||skill.SecondMaximum.IsEmpty)continue;
            found++;
            for(int branch=0;branch<=5;branch++)
            {
                Check.Equal(0,skill.Cap(100,(byte)branch));
                for(int stage=1;stage<=3;stage++)
                    Check.Equal(skill.SecondMaximum[branch*3+stage-1]>0,skill.Cap(100,(byte)(stage<<4|branch))>0);
            }
        }
        Check.True(found>=30,$"Only {found} awakening-only skills were checked");
        var blade=catalog.Get(0,303)!;
        Check.Equal(0,blade.Cap(100,0x31));Check.Equal(0,blade.Cap(100,5));Check.True(blade.Cap(100,0x15)>0);
        return Task.CompletedTask;
    }
    private static LocalCharacter Accepted(LocalQuestDefinition quest,LocalQuestCatalog quests,byte level)
    {
        var c=TownRouteCatalogTests.Character(level,quest.Required.Select(group=>group[0]).ToArray());
        c=c with {Gameplay=c.Gameplay with {Initialized=true}};
        return LocalQuestsRules.Accept(c,new(Guid.NewGuid(),1,c.Id,c.Revision,[]),quest,quests);
    }
    private static Task AdventureMazes()
    {
        using var resources=Open();var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var catalog=new LocalDungeonCatalog(resources);
        foreach(var (id,start,target) in new (ushort,uint,uint)[]{(7939,655811,655814),(7940,655815,655818)})
        {
            var quest=quests.Get(id)!;Check.True(quest.UnsupportedReason is null,quest.UnsupportedReason??"");
            var fresh=TownRouteCatalogTests.Character(75);
            fresh=fresh with {Gameplay=fresh.Gameplay with {Initialized=true}};
            Check.Equal(58548U,catalog.GetForCharacter(2,3,fresh,0,[])!.Start.MapId);
            Check.Throws<InvalidDataException>(()=>catalog.GetForCharacter(2,3,fresh,id,[]));
            var c=Accepted(quest,quests,75);
            var maze=catalog.GetForCharacter(2,3,c,id,[id])!;
            Check.Equal(maze,catalog.GetForCharacter(2,3,c,0,[id])!);
            Check.True(maze.QuestConnections.SetEquals([id]));Check.Equal(start,maze.Start.MapId);
            var boss=maze.Rooms.Single(room=>room.X==maze.BossX&&room.Y==maze.BossY);Check.Equal(target,boss.MapId);
            var run=LocalDungeonState.Empty with {Definition=maze,Room=boss};
            LocalQuestsRules.RequireDungeonObjective(quest,run,quests);
            Check.True(boss.Monsters.Any(m=>m is {Type:3,Dummy:false,BlocksRoom:true})
                ||LocalDungeonCombatRules.DungeonClearPlaceholderRoom(maze,boss),$"Boss map {target} has no supported clear path");
            var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,c.Id,c.Revision,[]);
            var other=LocalQuestsRules.AdvanceDungeon(c,assets,new("start",3,LocalQuestDungeonEventKind.RoomCleared,MapId:start),quests);
            Check.Equal(1U,other.Gameplay.Quests.Active[id].Remaining[0]);
            var done=LocalQuestsRules.AdvanceDungeon(c,assets,new("target",3,LocalQuestDungeonEventKind.RoomCleared,MapId:target),quests);
            Check.Equal(0U,done.Gameplay.Quests.Active[id].Remaining[0]);
        }
        return Task.CompletedTask;
    }
    private static Task AnyMonsterQuest()
    {
        using var resources=Open();var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var quest=quests.Get(7917)!;Check.True(quest.UnsupportedReason is null,quest.UnsupportedReason??"");
        Check.True(quest.Data.SequenceEqual(new[]{154,-1,-1,20}));
        var c=Accepted(quest,quests,95);var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,c.Id,c.Revision,[]);
        for(int n=0;n<20;n++)
        {
            Check.Equal((uint)(20-n),c.Gameplay.Quests.Active[7917].Remaining[0]);
            c=LocalQuestsRules.AdvanceDungeon(c,assets,new($"kill-{n}",154,LocalQuestDungeonEventKind.MonsterKilled,60000+n,1),quests);
        }
        Check.Equal(0U,c.Gameplay.Quests.Active[7917].Remaining[0]);
        return Task.CompletedTask;
    }
}
