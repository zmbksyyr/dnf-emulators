using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    // 宠物和装扮奖励不在普通道具表里，要按完整实例放进宠物栏、装扮栏。
    private static async Task QuestSpecialReward()
    {
        var seeded=await Seed("QUESTPET",true);var store=seeded.Store;var account=seeded.Account;
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var q=LocalQuestCatalog.Parse(100,MeetNpc+"[reward type]\n`[item]`\n[reward int data]\n63493 `[job]` 0 -1 1\n[/reward int data]\n");
        var pet=new LocalGiftSpecialProduct(SpecialAssetsTests.Template(LocalSpecialItemKind.Pet,id:63493),ImmutableDictionary<byte,ushort>.Empty,0,0,0){InitialPetName="PET"};
        var active=account.Selected! with {Gameplay=account.Selected!.Gameplay with {Quests=account.Selected.Gameplay.Quests with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(100,new(q.Hash,[0],ImmutableHashSet<string>.Empty))}}};
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,active,assets,default)){write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        LocalQuestsExecutor Executor(Func<uint,LocalGiftSpecialProduct?>? specials)=>new(store,new QuestCatalog(q),new ProgressionCatalog(),_=>null,new FoundationExecutor(),specials:specials);
        var refused=await Executor(null).ExecuteAsync(new LocalQuestCompleteCommand(100),Context(account,assets),default);
        Check.True(refused.Prepared is null);
        var done=Commit(await Executor(id=>id==63493?pet:null).ExecuteAsync(new LocalQuestCompleteCommand(100),Context(account,assets),default));
        Check.True(done.SpecialRewards&&done.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(100));
        var row=done.Account.Selected!.Gameplay.SpecialAssets.Items.Single();
        Check.True(row.Template.TemplateId==63493&&row.Location==7&&row.InstanceId!=Guid.Empty&&row.Pet is {NativeSerial:>0});
    }
}
