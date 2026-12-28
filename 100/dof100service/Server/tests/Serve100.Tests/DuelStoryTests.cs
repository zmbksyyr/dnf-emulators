using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class DuelStoryTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Duel story PVF 2676 to 2679 and 4740 4742 4744 require their accepted room and reward once",Story);
    }

    private sealed class Progression:ILocalProgressionCatalog
    {
        public long ThresholdForNext(byte level)=>long.MaxValue;
        public ushort SkillPointsAtLevel(byte level)=>0;
        public LocalCharacterStats Growth(byte job,byte level,byte growType,LocalCharacterStats saved)=>saved;
    }

    private static async Task Story()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalQuestCatalog(resources);
        catalog.Prepare([2674,2675,2676,2677,2678,2679,4740,4741,4742,4743,4744]);
        foreach(ushort id in new ushort[]{2676,2677,2678,2679,4740,4742,4744})
        {
            var quest=catalog.Get(id)!;
            Check.True(quest.UnsupportedReason is null,$"{id} {quest.UnsupportedReason}");
            if(id<4000)Check.True(LocalQuestDuelTraining.Supported(quest));
            else Check.Equal(11,quest.Targets.Length);
        }
        Check.True(catalog.Get(2679)!.Required is [[2674],[2678]]);
        Check.True(catalog.Get(2678)!.Rewards is [{Template:10092947,Count:1000}]);
        Check.True(catalog.Get(2679)!.Rewards is [{Template:100331546,Count:1}]);
        var templates=new LocalPvfItemTemplates(resources);
        templates.Prepare([100331543,10092947,100331546]);
        var commerce=new LocalCommerceCatalog(resources);
        commerce.PrepareGmSpecialItem(63493);
        Check.True(templates.Get(10092947)!=null&&templates.Get(100331546)!=null,"Missing duel reward templates");
        var modes=new LocalArcadeCatalog(resources);modes.Prepare();
        var f=await QuestCinematicTests.Fixture.Create("duel-story");
        var actor=f.Account.Selected!;
        var initial=actor with {Level=100,Gameplay=actor.Gameplay with {Quests=LocalQuestState.Empty with
            {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(4741,1).Add(4743,1)}}};
        var first=catalog.Get(2675)!;
        var forced=LocalGmQuestRules.Accept(initial,first,catalog);
        var ordinary=LocalQuestsRules.Accept(initial,f.Assets,first,catalog);
        Check.Equal(ordinary.Gameplay.Quests.Cleared,forced.Gameplay.Quests.Cleared);
        Check.Equal(ordinary.Gameplay.Quests.Active[2675].ObjectiveHash,forced.Gameplay.Quests.Active[2675].ObjectiveHash);
        Check.True(ordinary.Gameplay.Quests.Active[2675].Remaining.SequenceEqual(forced.Gameplay.Quests.Active[2675].Remaining));
        await f.Save(forced);
        var character=f.Account.Selected!;
        Check.True(LocalQuestsRules.AcceptanceIssue(character with {Job=15},catalog.Get(4740)!,catalog)!=null);
        var meet=catalog.Get(4740)!;
        var accepted=LocalQuestsRules.Accept(character,f.Assets,meet,catalog);
        var elsewhere=LocalQuestsRules.Trigger(accepted with {Town=38},f.Assets,meet,0,0,catalog);
        Check.Equal(1u,LocalQuestsRules.Remaining(elsewhere,f.Assets,meet,catalog));
        var met=LocalQuestsRules.Trigger(accepted,f.Assets,meet,0,0,catalog);
        Check.Equal(0u,LocalQuestsRules.Remaining(met,f.Assets,meet,catalog));
        var novice=LocalQuestsRules.Accept(character with {Level=35},f.Assets,catalog.Get(4742)!,catalog);
        Check.True(LocalDuelStory.HasLesson(novice,catalog)&&!LocalDuelStory.HasLesson(novice with {Level=34},catalog));
        Check.True(!LocalDuelStory.HasLesson(novice with {Job=15},catalog)&&!LocalDuelStory.HasLesson(character with {Level=35},catalog));
        var towns=new LocalTownRoutes(resources);towns.Prepare();
        var lobby=LocalDuelEntryRules.Spawn(LocalChannelKind.RankedDuel);
        Check.True(!towns.AllowsPosition(novice,lobby),"Ordinary duel lobby level gate");
        foreach(var point in new[]{lobby,LocalDuelEntryRules.ArcadeEntrance})
        {
            Check.True(LocalDuelStory.AllowsPosition(towns,novice,LocalChannelKind.RankedDuel,point,catalog),$"Level 35 lesson area {point.Area}");
            Check.True(!LocalDuelStory.AllowsPosition(towns,novice,LocalChannelKind.FreeDuel,point,catalog));
            Check.True(!LocalDuelStory.AllowsPosition(towns,character with {Level=35},LocalChannelKind.RankedDuel,point,catalog));
            Check.True(!LocalDuelStory.AllowsPosition(towns,novice,LocalChannelKind.RankedDuel,point with {Area=1},catalog));
        }
        Check.True(LocalQuestsRules.AcceptanceIssue(character,catalog.Get(2679)!,catalog)!=null);
        var firstBranch=character with {Gameplay=character.Gameplay with {Quests=LocalQuestState.Empty with
            {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(2674,1)}}};
        Check.True(LocalQuestsRules.AcceptanceIssue(firstBranch,catalog.Get(2679)!,catalog)==null);
        foreach(ushort id in new ushort[]{2675,2676,2677,2678,2679,4742,4744})
        {
            var quest=catalog.Get(id)!;
            using(var save=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.Selected},false,default))
            {save.Commit();f.Account=save.Proposed;}
            f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
            LocalArcadeState? room=null;
            LocalDuelTrainingSkills? training=null;
            var arena=new LocalArcadeExecutor(f.Store,modes,new FoundationExecutor(),true,catalog);
            var tasks=new LocalDuelTrainingSkillsExecutor(f.Store,new LocalGameplayRulesTests.SkillsCatalog(),catalog,
                new LocalQuestsExecutor(f.Store,catalog,new Progression(),templates.Get,new FoundationExecutor(),
                    delegatedCombat:true,specials:commerce.FindGmSpecialItem),delegatedCombat:true);
            CommandContext Context()
            {
                var context=f.Context();
                var modules=context.Snapshot.Modules!.SetItem(typeof(LocalChannelState),
                    new LocalChannelState(LocalChannelKind.RankedDuel,true,LocalDuelEntryRules.ArcadeEntrance));
                if(room!=null)modules=modules.SetItem(typeof(LocalArcadeState),room);
                if(training!=null)modules=modules.SetItem(typeof(LocalDuelTrainingSkills),training);
                return context with {Snapshot=context.Snapshot with {Modules=modules}};
            }
            async Task Apply(SessionCommand command,LocalArcadeStatus expected)
            {
                var effect=await arena.ExecuteAsync(command,Context(),default);
                using var prepared=effect.Prepared;
                var published=prepared is null?effect:prepared.Commit()??prepared.Success;
                var result=(LocalArcadeOutcome)published.Outcome!;
                Check.True(result.Result==expected,$"{id} {expected}: {result.Result} {result.Reason}");
                if(result.Apply)room=result.Run;
                if(expected!=LocalArcadeStatus.Completed)return;
                Check.True(result.ActiveQuests.Any(row=>row.Id==id&&row.Remaining==0));
                f.Account=result.Account;f.Assets=result.SavedAssets!;
            }
            async Task Quest(SessionCommand command,LocalGameplayStatus expected)
            {
                var effect=await tasks.ExecuteAsync(command,Context(),default);using var prepared=effect.Prepared;
                var published=prepared is null?effect:prepared.Commit()??prepared.Success;
                var result=(LocalGameplayOutcome)published.Outcome!;
                Check.True(result.Result==expected,$"{id} {expected}: {result.Result} {result.Reason}");
                if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;f.Replay=result.QuestReplay??f.Replay;training=result.TrainingSkills??training;}
            }
            LocalArcadeCreateCommand Create(byte difficulty,byte kind=3)=>new(difficulty,true,
                [0,2,0,0,0,65,73,0,0,0,kind,(byte)(difficulty+1)]){Kind=kind};
            if(id==2675)
            {
                await Quest(new LocalQuestTriggerCommand(2675,0,0),LocalGameplayStatus.Progressed);
                await Quest(new LocalQuestCompleteCommand(2675),LocalGameplayStatus.Completed);
                var handIn=f.Account.Selected!;
                Check.True(LocalQuestsRules.AcceptanceIssue(handIn,catalog.Get(2676)!,catalog)==null);
                var ranked=new LocalChannelState(LocalChannelKind.RankedDuel,true,LocalDuelEntryRules.ArcadeEntrance);
                var flags=LocalQuestsModule.NativeCleared(handIn,ranked);
                Check.Equal((byte)1,flags[4+2675]);
                Check.Equal((byte)0,flags[4+2676]);
                Check.Bytes(LocalQuestsModule.NativeCleared(LocalGmQuestRules.Clear(ordinary,first),ranked),flags);
                await f.Reconnect(Guid.NewGuid());
                Check.Bytes(flags,LocalQuestsModule.NativeCleared(f.Account.Selected!,ranked));
                continue;
            }
            await Quest(new LocalQuestAcceptCommand(id),LocalGameplayStatus.Accepted);
            if(id is 2676 or 2678)
            {
                Check.Equal(id==2676?(byte)35:(byte)50,LocalDuelTrainingSkillRules.Level(id));
                Check.True(f.Account.Selected!.Gameplay.Quests.Active[id].Remaining is [1,1,1]);
                await Apply(Create(0,1),LocalArcadeStatus.Rejected);
                await Quest(new LocalSkillResetCommand(0,3),LocalGameplayStatus.SkillsReset);
                await Quest(new LocalSkillTrainCommand(new(0,3,[new(10,1,false)])),LocalGameplayStatus.Learned);
                Check.True(f.Account.Selected!.Gameplay.Quests.Active[id].Remaining is [0,1,1]);
                await Apply(Create(0,1),LocalArcadeStatus.Created);
                Check.Equal(id==2676?(byte)12:(byte)13,room!.PracticeIndex);
                await Quest(new LocalQuestTriggerCommand(id,0x20,0){HasExplicitTrigger=true},LocalGameplayStatus.Progressed);
            }
            if(id==2679)await Apply(Create(1),LocalArcadeStatus.Rejected);
            if(id is 4742 or 4744)
            {
                Check.Throws<InvalidDataException>(()=>LocalQuestsRules.ImportActive(quest,0));
                await Quest(new LocalQuestTriggerCommand(id,0,0),LocalGameplayStatus.Progressed);
                await Quest(new LocalQuestTriggerCommand(id,0,1),LocalGameplayStatus.Rejected);
                if(id==4744)
                {
                    await Apply(Create(0),LocalArcadeStatus.Created);
                    Check.True(room!.Lesson==null);
                    await Apply(new LocalArcadeLeaveCommand(0,254),LocalArcadeStatus.Left);
                }
            }
            await Quest(new LocalQuestCompleteCommand(id),LocalGameplayStatus.Rejected);
            byte difficulty=id switch{2679=>2,2678 or 4744=>1,_=>0};
            await Apply(Create(difficulty),LocalArcadeStatus.Created);
            var mode=room!.Definition;
            Check.Equal(id switch{2676=>80,2677=>81,2678=>82,_=>(int)difficulty},(int)mode.Index);
            for(byte round=1;round<=mode.Rounds;round++)
            {
                uint opponent=mode.FixedOpponents.TryGetValue(round,out uint chosen)?chosen:(mode.RandomOpponents??mode.Opponents).First();
                var start=new LocalArcadeRoundCommand(0,opponent,(byte)mode.Rounds,round,0,0,false,0,0);
                var win=start with {Phase=1,Won=true,Elapsed=500};
                if(round==1)await Apply(win,LocalArcadeStatus.Rejected);
                await Apply(start,LocalArcadeStatus.RoundStarted);
                Check.True(LocalQuestsRules.Remaining(f.Account.Selected!,f.Assets,quest,catalog)>0);
                if(round==mode.Rounds&&id==4744)
                {
                    f.Sql("CREATE TRIGGER reject_lesson BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'lesson rollback'); END");
                    try{await Apply(win,LocalArcadeStatus.Rejected);}
                    finally{f.Sql("DROP TRIGGER reject_lesson");}
                    Check.Equal(1u,LocalQuestsRules.Remaining(f.Account.Selected!,f.Assets,quest,catalog));
                }
                await Apply(win,round==mode.Rounds?LocalArcadeStatus.Completed:LocalArcadeStatus.RoundFinished);
                await Apply(win,LocalArcadeStatus.ReportReplay);
            }
            await Quest(new LocalQuestCompleteCommand(id),LocalGameplayStatus.Completed);
            var facts=f.Facts();
            await Quest(new LocalQuestCompleteCommand(id),LocalGameplayStatus.Completed);
            Check.Equal(facts,f.Facts());
            await f.Reconnect(Guid.NewGuid());
            Check.True(f.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(id));
        }
        Check.Equal(1000u,LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==10092947).Count);
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==100331546).Count);
    }
}
