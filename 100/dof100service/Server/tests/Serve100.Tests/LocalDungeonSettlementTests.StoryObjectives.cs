using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task StoryObjectiveChecks(LocalQuestCatalog quests,LocalDungeonDefinition d)
    {
        // 8720 空场和战斗层同一坐标。冷读后只保留任务、死亡和物品回执，不再有本局状态。
        var quest=quests.Get(8720)!;
        var room=d.Rooms.Single(r=>r.MapId==400000709);
        var stage=room.CinematicLayer!;
        var f=await Seed("story-objectives",room,quests:new LocalGameplayRulesTests.QuestCatalog(quest,quests.Get(8719)!),dungeonId:d.Id);
        var c=f.Account.Selected!;
        var state=LocalQuestState.Empty with
        {
            Active=LocalQuestState.Empty.Active.Add(8720,c.Gameplay.Quests.Active[8720]),
            Cleared=LocalQuestState.Empty.Cleared.Add(8717,1).Add(8718,1).Add(8719,1)
        };
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,
            c with {Level=100,Gameplay=c.Gameplay with {Quests=state}},f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        f.Run=f.Run with {Definition=d,Gate=246,RewardLevel=100,Room=room,Visited=[(6,1)],InitializedRooms=[(6,1)]};
        var actor=f.Account.Selected!;
        Check.True(LocalQuestsRules.HasPendingRoomObjective(actor,f.Quests,f.Run,room));
        var baseClear=LocalDungeonCombatRules.AdvanceRoom(actor,f.Assets,f.Run,room,f.Quests);
        Check.Equal(1U,baseClear.Gameplay.Quests.Active[8720].Remaining[0]);
        f.Run=f.Run with {InCinematicLayer=true,InitializedLayers=[(6,1)]};
        ushort boss=LocalDungeonNavigation.SceneActorBase(f.Run);
        var death=Death(boss,ushort.MaxValue);
        var result=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,death with {CompleteBody=death.CompleteBody.SetItem(68,7)})).Outcome!;
        Check.True(result.Result==LocalDungeonCombatStatus.Accepted,result.Reason??"Missing 8720 movie death");
        Check.True(f.Run.DungeonCleared&&f.Account.Selected!.Gameplay.Quests.Active[8720].Remaining is [0]);
        LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected!,f.Assets,quest,f.Quests,f.Run,f.Account);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected!,
            f.Assets with {Receipts=f.Assets.Receipts.Remove(LocalDungeonCombatRules.DeathKey(f.Run,stage,boss))},
            quest,f.Quests,f.Run,f.Account));
        f.Store=new(f.Path);
        f.Account=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        f.Run=LocalDungeonState.Empty;
        var handIn=new LocalQuestsExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),_=>null,new FoundationExecutor());
        async Task<LocalGameplayOutcome> Submit(SessionCommand command)
            =>(LocalGameplayOutcome)f.Apply(await handIn.ExecuteAsync(command,f.Context,default)).Outcome!;
        Check.Equal(LocalGameplayStatus.Progressed,(await Submit(new LocalQuestTriggerCommand(8720,0,0))).Result);
        Check.True(!f.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(8720));
        var claim=await Submit(new LocalQuestCompleteCommand(8720));
        Check.True(claim.Result==LocalGameplayStatus.Completed,claim.Reason??"8720 cold hand-in");
        long revision=f.Assets.Revision;
        Check.Equal(LocalGameplayStatus.Completed,(await Submit(new LocalQuestCompleteCommand(8720))).Result);
        Check.Equal(revision,f.Assets.Revision);

        // 两种目标、同码多实例、跨房累计及地图别名分别校验，不依赖某个剧情编号。
        var target=quest with {Id=24600,Kind=LocalQuestKind.HuntMonster,Data=[101,1,11,3,101,1,12,1],DestinationDungeons=[101]};
        var catalog=new LocalGameplayRulesTests.QuestCatalog(target);
        var testRoom=new LocalDungeonRoom(0,0,900,[new(11,1,3,false),new(11,1,3,false),new(12,1,3,false)])
            {MapAliases=[901],PassiveObjectCodes=[13099,13099]};
        var run=LocalDungeonState.Empty with {RunId=Guid.NewGuid(),Room=testRoom,
            Definition=new LocalDungeonDefinition(101,1,0,0,0,testRoom){Difficulty=2,QuestConnections=[24600]}};
        LocalCharacter Active(LocalQuestDefinition q,ImmutableArray<uint> remaining)
            =>actor with {Gameplay=actor.Gameplay with {Quests=LocalQuestState.Empty with
                {Active=LocalQuestState.Empty.Active.Add(q.Id,new(q.Hash,remaining,ImmutableHashSet<string>.Empty))}}};
        var hunting=Active(target,[3,1]);
        Check.True(LocalQuestsRules.HasPendingMonsterKillInRoom(hunting,catalog,run,testRoom));
        Check.True(!LocalQuestsRules.CompletesPendingMonsterKillInRoom(hunting,catalog,run,testRoom,12));
        Check.True(!LocalQuestsRules.CompletesPendingMonsterKillInRoom(Active(target,[3,0]),catalog,run,testRoom,11));
        var last=run with {DeadActors=[402,404]};
        Check.True(LocalQuestsRules.CompletesPendingMonsterKillInRoom(Active(target,[2,0]),catalog,last,testRoom,11));
        Check.True(!LocalQuestsRules.HasPendingMonsterKillInRoom(Active(target,[1,0]),catalog,
            last with {DeadActors=[402,403,404]},testRoom));
        var count=target with {Kind=LocalQuestKind.ClearCondition,Subtype=11,Data=[101,1,2]};
        var rooms=new LocalGameplayRulesTests.QuestCatalog(count);
        var one=LocalDungeonCombatRules.AdvanceRoom(Active(count,[2]),f.Assets,run,testRoom,rooms);
        Check.Equal(1U,one.Gameplay.Quests.Active[count.Id].Remaining[0]);
        Check.True(LocalQuestsRules.HasPendingRoomObjective(one,rooms,run,testRoom));
        var second=testRoom with {X=1,MapId=902,MapAliases=[]};
        Check.True(!LocalQuestsRules.HasPendingRoomObjective(one,rooms,run,second));
        var done=LocalDungeonCombatRules.AdvanceRoom(one,f.Assets,run,second,rooms);
        Check.Equal(0U,done.Gameplay.Quests.Active[count.Id].Remaining[0]);
    }
}
