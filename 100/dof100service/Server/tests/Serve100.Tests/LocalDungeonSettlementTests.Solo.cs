using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task SoloLessonPvf()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(pvf);quests.Prepare();
        using var scope=LocalTitleQuestRules.UseCatalog(LocalTitleBookCatalog.Load(pvf));
        foreach(var name in new[]{"单挑","擂台","配合","个人","独胜","双胜","助阵"})
            Check.True(LocalSoloLessons.Resolve(name,quests)!=null,name+" missing from PVF");
        Check.Equal(4,quests.All.Count(q=>q.Kind==LocalQuestKind.SoloDuel));
        var single=LocalSoloLessons.Resolve("单挑",quests)!;
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.ImportActive(quests.Get(single.Quest)!,0));
        var f=await StoryActor(39,0,45);f.Quests=quests;
        var executor=new LocalQuestsExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),
            _=>null,new FoundationExecutor(),delegatedCombat:true);
        async Task Send(SessionCommand cmd,LocalGameplayStatus expected)
        {
            var outcome=(LocalGameplayOutcome)f.Apply(await executor.ExecuteAsync(cmd,f.Context,default)).Outcome!;
            Check.True(outcome.Result==expected,$"{cmd} {outcome.Result} {outcome.Reason}");
        }
        await Send(new LocalQuestAcceptCommand(single.Quest),LocalGameplayStatus.Rejected);
        var c=f.Account.Selected! with {X=1934,Y=162,Revision=f.Account.Selected!.Revision+1};
        using(var save=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=c,Characters=[c]},false,default))
        {save.Commit();f.Account=save.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        var maps=new LocalDungeonCatalog(pvf,quests);
        var entry=new LocalDungeonExecutor(f.Store,new ExitTowns(),maps,new FoundationExecutor(),f.Store,quests,true);
        var request=new LocalDungeonEnterCommand(single.Dungeon,true,0){Difficulty=2,SoloLesson=single};
        async Task Enter(LocalDungeonEnterCommand cmd,bool ok)
        {
            var outcome=(LocalDungeonOutcome)f.Apply(await entry.ExecuteAsync(cmd,f.Context,default)).Outcome!;
            Check.True(outcome.Result==(ok?LocalDungeonStatus.EntryStarted:LocalDungeonStatus.Rejected),outcome.Reason??"unexpected entry");
        }
        await Enter(request,false);
        await Send(new LocalQuestAcceptCommand(single.Quest),LocalGameplayStatus.Accepted);
        await Send(new LocalQuestCompleteCommand(single.Quest),LocalGameplayStatus.Rejected);
        await Enter(request with {PartySize=2},false);
        await Enter(request with {SoloLesson=single with {Goal=1}},false);
        await Enter(request,true);
        Check.True(f.Run.Definition!.QuestConnections.IsEmpty&&f.Run.Definition.Start.Monsters.All(m=>m.Level==45));
        var load=(LocalDungeonOutcome)f.Apply(await entry.ExecuteAsync(new LocalDungeonLoadedCommand(),f.Context,default)).Outcome!;
        Check.True(load.Result==LocalDungeonStatus.Loaded,load.Reason??load.Result.ToString());
        uint Left()=>f.Account.Selected!.Gameplay.Quests.Active[single.Quest].Remaining[0];
        Check.Equal(15u,Left());
        for(int i=0;i<4;i++)
        {
            ushort actor=checked((ushort)(f.Run.ActorFirst+i));
            await Kill(f,actor);
            Check.Equal(14u-(uint)i,Left());
            f.Apply(await Combat(f,Death(actor,c.Id)));
            Check.Equal(14u-(uint)i,Left());
        }
        Check.True(f.Run.DungeonCleared);
        Check.Equal(11u,(await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default))
            .Selected!.Gameplay.Quests.Active[single.Quest].Remaining[0]);
        var cards=new LocalTournamentExecutor(f.Store,new LocalPvfItemTemplates(pvf),new LocalRevivalExecutor(f.Store,new FoundationExecutor()));
        foreach(SessionCommand cmd in new SessionCommand[]{new LocalTournamentCardsCommand(),new LocalTournamentClaimCommand(0,0)})
            Check.True((await cards.ExecuteAsync(cmd,f.Context,default)).Outcome is LocalTournamentOutcome {Result:LocalTournamentStatus.Rejected});
        Check.True(!f.Assets.Receipts.ContainsKey(LocalTournamentRules.ClaimKey(f.Run)));
        var run=f.Run;
        var exit=new LocalTournamentExitExecutor(f.Store,cards);
        var leave=new LocalDungeonSettlementExitCommand(1,3,[1,3,1]);
        Check.True(f.Apply(await exit.ExecuteAsync(leave,f.Context,default)).Outcome is LocalDungeonSettlementOutcome
            {Result:LocalDungeonSettlementStatus.Exited});
        Check.True(!f.Assets.Receipts.ContainsKey(LocalTournamentRules.ClaimKey(run)));
        Check.True((await exit.ExecuteAsync(leave,f.Context,default)).Outcome is LocalDungeonSettlementOutcome
            {Result:LocalDungeonSettlementStatus.ExitReplay});
        foreach(var name in new[]{"独胜","双胜","助阵","擂台","配合","个人"})
        {
            var raw=LocalSoloLessons.Resolve(name,quests)!;
            var hero=raw.Title?c:LocalQuestsRules.Accept(c,f.Assets,quests.Get(raw.Quest)!,quests);
            var course=LocalSoloLessons.Bind(hero,quests,raw)??throw new InvalidDataException(name+" not eligible");
            var arena=LocalTournamentRules.Freeze(maps.SoloArena(course.Dungeon)!,55,course);
            Check.Equal(name=="个人"?50:45,(int)arena.Start.Monsters[0].Level);
            var round=run with {RunId=Guid.NewGuid(),Definition=arena,Room=arena.Start,SoloLesson=course,DeadActors=[]};
            for(int i=0;i<4;i++)
            {
                round=round with {DeadActors=round.DeadActors.Add((ushort)(round.ActorFirst+i)),DungeonCleared=i==3};
                Check.Equal(hero,LocalSoloLessons.Win(hero,quests,round with {TitleGmKill=true}));
                if(course.Combined)
                {
                    Check.Equal(hero,LocalSoloLessons.Win(hero,quests,round with {SoloSkills=null}));
                    round=round with {SoloSkills=new(301,100,0,true)};
                }
                hero=LocalSoloLessons.Win(hero,quests,round);
                int wins=name switch {"独胜" or "个人"=>i+1,"双胜"=>(i+1)/2,_=>i==3?1:0};
                int remaining=course.Title?LocalTitleQuestRules.Remaining(hero,LocalTitleQuestRules.Catalog.Single(t=>t.Quest==course.Quest))
                    :(int)hero.Gameplay.Quests.Active[course.Quest].Remaining[0];
                Check.Equal(course.Goal-wins,remaining);
            }
        }
    }
}
