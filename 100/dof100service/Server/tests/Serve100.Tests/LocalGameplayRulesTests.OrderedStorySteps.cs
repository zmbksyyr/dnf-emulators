using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    private static async Task OrderedStorySteps()
    {
        // 3532 的三段 NPC 顺序；用最小脚本隔离场景资源和等级。
        var parent=LocalQuestCatalog.Parse(3532,MeetNpc.Replace("[normal]","[epic]").Replace("meet npc","quest clear")
            .Replace("[sub type]\n-1","[sub type]\n2").Replace("100\n[/int data]","3561 3562 3563\n[/int data]"));
        LocalQuestDefinition Step(ushort id)=>LocalQuestCatalog.Parse(id,MeetNpc.Replace("[normal]","[sub]")+"[main quest]\n3532\n");
        var first=Step(3561);var second=Step(3562);var last=Step(3563);
        var catalog=new QuestCatalog(parent,first,second,last){Award=0};
        var seeded=await Seed("STEPS",true);var store=seeded.Store;var account=seeded.Account;
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default))
        {write.Commit();account=write.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var executor=new LocalQuestsExecutor(store,catalog,new ProgressionCatalog(),_=>null,new FoundationExecutor());
        await Apply(new LocalQuestAcceptCommand(parent.Id),LocalGameplayStatus.Accepted);
        Pending(first);
        await Apply(new LocalQuestAcceptCommand(first.Id),LocalGameplayStatus.Accepted);
        await Apply(new LocalQuestAcceptCommand(parent.Id),LocalGameplayStatus.Accepted);
        Pending(first);
        await Reject(new LocalQuestAcceptCommand(second.Id));
        await Reject(new LocalQuestCompleteCommand(first.Id));
        await Reject(new LocalQuestAbandonCommand(first.Id));
        await Apply(new LocalQuestTriggerCommand(first.Id,0,0),LocalGameplayStatus.Progressed);
        var discarded=await executor.ExecuteAsync(new LocalQuestCompleteCommand(first.Id),Context(account,assets),default);
        using(var write=discarded.Prepared!)
        {
            var preview=(LocalGameplayOutcome)write.Success.Outcome!;
            Check.True(preview.Account.Selected!.Gameplay.Quests.Active.ContainsKey(second.Id));
        }
        var saved=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.True(saved.Selected!.Gameplay.Quests.Active.ContainsKey(first.Id));
        Check.True(!saved.Selected!.Gameplay.Quests.Active.ContainsKey(second.Id));
        await Apply(new LocalQuestCompleteCommand(first.Id),LocalGameplayStatus.Completed);
        Pending(second);
        await Apply(new LocalQuestCompleteCommand(first.Id),LocalGameplayStatus.Completed);
        Check.Equal(1,assets.Receipts.Count);
        await Apply(new LocalQuestAbandonCommand(parent.Id),LocalGameplayStatus.Abandoned);
        Check.Equal(0,account.Selected!.Gameplay.Quests.Active.Count);
        Check.Equal((byte)1,account.Selected!.Gameplay.Quests.Cleared[first.Id]);

        // 模拟旧存档：父仍活跃，但没有挂子任务。重接只能补当前一步。
        var old=LocalQuestsRules.Accept(account.Selected!,assets,parent,catalog);
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,old,assets,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        foreach(var blocked in new[]{second with {Parent=3533},second with {MinimumLevel=90},
            second with {AcceptItems=[new(123,1)]},second with {UnsupportedReason="unprepared"}})
        {
            var incomplete=new QuestCatalog(parent,first,blocked,last);
            var check=new LocalQuestsExecutor(store,incomplete,new ProgressionCatalog(),_=>null,new FoundationExecutor());
            var unchanged=await check.ExecuteAsync(new LocalQuestAcceptCommand(parent.Id),Context(account,assets),default);
            Check.True(unchanged.Prepared is null);
            Check.Equal(LocalGameplayStatus.Accepted,((LocalGameplayOutcome)unchanged.Outcome!).Result);
        }
        await Apply(new LocalQuestAcceptCommand(parent.Id),LocalGameplayStatus.Accepted);
        Pending(second);
        await Apply(new LocalQuestTriggerCommand(second.Id,0,0),LocalGameplayStatus.Progressed);
        await Apply(new LocalQuestCompleteCommand(second.Id),LocalGameplayStatus.Completed);
        Pending(last);
        await Apply(new LocalQuestTriggerCommand(last.Id,0,0),LocalGameplayStatus.Progressed);
        await Apply(new LocalQuestCompleteCommand(last.Id),LocalGameplayStatus.Completed);
        Check.Equal(parent.Id,account.Selected!.Gameplay.Quests.Active.Keys.Single());
        Check.Equal(0u,LocalQuestsRules.Remaining(account.Selected!,assets,parent,catalog));
        await Apply(new LocalQuestCompleteCommand(parent.Id),LocalGameplayStatus.Completed);
        Check.Equal(0,account.Selected!.Gameplay.Quests.Active.Count);
        Check.Equal(4,assets.Receipts.Count);

        void Pending(LocalQuestDefinition step)
        {
            var c=account.Selected!;var active=c.Gameplay.Quests.Active;
            Check.Equal(2,active.Count);Check.True(active.ContainsKey(parent.Id));
            Check.True(!active[step.Id].NpcMet);
            Check.Equal(1u,LocalQuestsRules.Remaining(c,assets,step,catalog));
        }
        async Task Apply(SessionCommand command,LocalGameplayStatus expected)
        {
            var result=Commit(await executor.ExecuteAsync(command,Context(account,assets),default));
            Check.Equal(expected,result.Result);account=result.Account;assets=result.Assets!;
        }
        async Task Reject(SessionCommand command)
        {
            var result=await executor.ExecuteAsync(command,Context(account,assets),default);
            Check.True(result.Prepared is null);
            Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)result.Outcome!).Result);
        }
    }
}
