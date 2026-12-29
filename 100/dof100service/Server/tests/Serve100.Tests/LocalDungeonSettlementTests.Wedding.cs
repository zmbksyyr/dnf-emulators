using System.Diagnostics;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task WeddingTrialPvf()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        const ushort clear=20737,delivery=20738;
        var quests=new LocalQuestCatalog(pvf);quests.Prepare([clear,delivery,20739]);
        Check.True(quests.Get(clear) is {Kind:LocalQuestKind.ClearCondition,Data:[-1,-1,5]},quests.Get(clear)?.UnsupportedReason??"clear");
        Check.True(quests.Get(delivery) is {Kind:LocalQuestKind.Seeking,Materials:[{Template:10002610,Count:1}]},quests.Get(delivery)?.UnsupportedReason??"delivery");
        Check.True(quests.Get(20739)?.UnsupportedReason is not null);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.ImportActive(quests.Get(clear)!,0));
        var items=new LocalPvfItemTemplates(pvf);items.Prepare([10002610,10002616,10002617,10002901]);
        var box=new LocalCommerceCatalog(pvf).EnsureGiftBox(10002616)!;
        Check.True(box is {RequestOpcode:160,RandomPools:[{Entries:[{Reward.TemplateId:10002610},{Reward.TemplateId:10002617}]}]});
        var f=await StoryActor(39,0,30);f.Quests=quests;
        var executor=new LocalQuestsExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),items.Get,new FoundationExecutor());
        async Task Send(SessionCommand command,LocalGameplayStatus expected)
        {
            var response=(LocalGameplayOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!;
            Check.True(response.Result==expected,$"{command} {response.Result} {response.Reason}");
        }
        uint Left()=>f.Account.Selected!.Gameplay.Quests.Active[clear].Remaining[0];
        long Count(uint item)=>LocalItemRules.All(f.Assets).Where(row=>row.Template.TemplateId==item).Sum(row=>row.Count);
        await Send(new LocalQuestAcceptCommand(clear),LocalGameplayStatus.Rejected);
        var c=f.Account.Selected! with {X=2306,Y=156,Revision=f.Account.Selected!.Revision+1};
        using(var save=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=c,Characters=[c]},false,default))
        {save.Commit();f.Account=save.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        var chat=new PacketWriter().U8(2).U16(0).U32(0).Block(CodePagesEncodingProvider.Instance.GetEncoding(936)!.GetBytes("考验接取")).Bytes();
        Check.True(LocalQuestsModule.PriestRequest(c,chat)=="考验接取"&&LocalQuestsModule.PriestRequest(c with {Area=8},chat) is null);
        await Send(new LocalQuestAcceptCommand(delivery),LocalGameplayStatus.Rejected);
        await Send(new LocalQuestAcceptCommand(clear),LocalGameplayStatus.Accepted);
        await Send(new LocalQuestCompleteCommand(clear),LocalGameplayStatus.Rejected);
        Check.Equal(5u,Left());
        var room=new LocalDungeonRoom(0,0,901,[new(11,1,0),new(12,1,3)]);
        var map=new LocalDungeonDefinition(3,1,0,0,0,room){ResourceHash=new('A',64)};
        var prototype=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,c.Id,LocalDungeonPhase.Ready,2,[3],map,123)
            {Room=room,RewardLevel=30,Visited=[(0,0)],InitializedRooms=[(0,0)],RunId=Guid.NewGuid()};
        Check.Equal(Guid.Empty,LocalWeddingTrial.Bind(f.Account.Selected!,prototype,2,quests).WeddingTrialRun);
        Check.Equal(Guid.Empty,LocalWeddingTrial.Bind(f.Account.Selected!,prototype with {Definition=map with {QuestConnections=[3001]}},1,quests).WeddingTrialRun);
        Check.Equal(Guid.Empty,LocalWeddingTrial.Bind(f.Account.Selected!,prototype with {Definition=map with {EventDungeon=true}},1,quests).WeddingTrialRun);
        for(uint remaining=5;remaining>0;remaining--)
        {
            f.Run=LocalWeddingTrial.Bind(f.Account.Selected!,prototype with {RunId=Guid.NewGuid(),StartedAtTimestamp=Stopwatch.GetTimestamp()},1,quests);
            Check.Equal(f.Run.RunId,f.Run.WeddingTrialRun);
            await Kill(f,402);await Kill(f,403);
            Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss(owner:c.Id))).Result);
            Check.Equal(remaining,Left());
            Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
            Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(f,Play())).Result);
            Check.Equal(remaining-1,Left());
        }
        f.Run=LocalDungeonState.Empty;
        await Send(new LocalQuestCompleteCommand(clear),LocalGameplayStatus.Completed);
        await Send(new LocalQuestCompleteCommand(clear),LocalGameplayStatus.Completed);
        Check.Equal(1L,Count(10002616));
        await Send(new LocalQuestAcceptCommand(delivery),LocalGameplayStatus.Accepted);
        await Send(new LocalQuestCompleteCommand(delivery),LocalGameplayStatus.Rejected);
        ushort slot=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==10002616).Slot;
        var opened=LocalGiftBoxRules.Plan(f.Account,f.Assets,slot,[],box,DateTimeOffset.UtcNow,random:_=>0);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,opened.Character,opened.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(1L,Count(10002610));
        await Send(new LocalQuestCompleteCommand(delivery),LocalGameplayStatus.Completed);
        await Send(new LocalQuestCompleteCommand(delivery),LocalGameplayStatus.Completed);
        Check.Equal(0L,Count(10002610));Check.Equal(5L,Count(10002901));
    }
}
