using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class QuestCallbackReplayTests
{
    private static Task PastStoryMaterials()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(pvf);
        quests.Prepare([3449,3456,3458,3472,3473,3460,3469,3476,3477,3483,3509,3649,3693]);
        var items=new LocalPvfItemTemplates(pvf);items.Prepare([10164800,10164767]);
        var actor=TownRouteCatalogTests.Character(62,3448,3455,3457,3459,3468,3482,3508);
        actor=actor with {Gameplay=actor.Gameplay with {Initialized=true}};
        var empty=new LocalAssetsSnapshot(Guid.NewGuid(),1,actor.Id,actor.Revision,[]);
        LocalCharacter Skip(LocalCharacter c)=>LocalPastQuestsRules.Complete(c,quests.PastQuests,default);
        var after=Skip(actor);
        // 13 个固定奖励减去子步 3473 交付的 3 个，正好是 3509 的 10 个毁灭纪小碎片。
        Check.True(after.Gameplay.Quests.Cleared.ContainsKey(3473)&&!after.Gameplay.Quests.Cleared.ContainsKey(3509));
        Check.True(quests.Get(3509)!.Materials is [{Template:10164800,Count:10}]);
        Check.True(LocalPastQuestsRules.PlanStoryMaterials(actor,after,empty,quests,items.Get)
            is [{Template.TemplateId:10164800,Count:10}]);
        var later=actor with {Level=63};
        Check.True(LocalPastQuestsRules.PlanStoryMaterials(later,Skip(later),empty,quests,items.Get).IsEmpty);
        var box=actor with {Level=79,Gameplay=actor.Gameplay with
            {Quests=actor.Gameplay.Quests with {Cleared=actor.Gameplay.Quests.Cleared.Add(3648,1)}}};
        Check.True(quests.Get(3693) is {Parent:3656,Materials:[{Template:10164767,Count:1}]});
        Check.True(LocalPastQuestsRules.PlanStoryMaterials(box,Skip(box),empty,quests,items.Get)
            is [{Template.TemplateId:10164767,Count:1}]);

        var fragment=items.Get(10164800)!;
        LocalAssetsSnapshot Held(uint count,bool locked=false,long? expiry=null)=>empty with
            {Items=[new(Guid.NewGuid(),fragment,count,0,177,new(0,0,Locked:locked,ExpiresAt:expiry),new byte[119].ToImmutableArray(),[])]};
        Check.True(LocalPastQuestsRules.PlanStoryMaterials(actor,after,Held(10,true),quests,items.Get).IsEmpty);
        Check.True(LocalPastQuestsRules.PlanStoryMaterials(actor,after,Held(7),quests,items.Get) is [{Count:3}]);
        Check.True(LocalPastQuestsRules.PlanStoryMaterials(actor,after,Held(7,false,1),quests,items.Get) is [{Count:10}]);
        Check.True(LocalPastQuestsRules.PlanStoryMaterials(after,after,empty,quests,items.Get).IsEmpty);
        var first=Skip(actor with {Level=55});
        Check.True(LocalPastQuestsRules.PlanStoryMaterials(first,after,Held(1),quests,items.Get) is [{Count:9}]);
        Check.True(LocalPastQuestsRules.PlanStoryMaterials(first,after,empty,quests,items.Get) is [{Count:9}]);
        foreach(var other in new[]{fragment with {FirstBagSlot=121,LastBagSlot=176},fragment with {AccountCommonInventory=true},
            fragment with {PvfGiftItem=true,ResourceExpiration=1},fragment with {PvfGiftItem=true,RelativeLifetimeSeconds=30},
            fragment with {PvfGiftItem=true,DailyDeletion=true},fragment with {PvfGiftItem=true,WeeklyDeletionDay=3},
            fragment with {PvfGiftItem=true,FatigueTimeMonthlyDeletion=true}})
            Check.True(LocalPastQuestsRules.PlanStoryMaterials(actor,after,empty,quests,_=>other).IsEmpty);

        var source=quests.Get(3449)! with {RewardRows=[new(new(10164800,2),0,0),new(new(10164800,5),1)],
            SelectionRewardRows=[new(new(10164800,3))]};
        var need=quests.Get(3509)!;
        uint Plan(LocalQuestDefinition target)=>LocalPastQuestsRules.PlanStoryMaterials(actor,after,empty,
            new PastCatalog([source,target],[]),items.Get).SingleOrDefault()?.Count??0;
        Check.Equal(2U,Plan(need));
        Check.Equal(2U,Plan(need with {Answers=[(999,0)]}));
        foreach(var blocked in new[]{need with {Job=1},need with {Grow=1},need with {GrowNumber=1},
            need with {Targets=[new(1,-1,-1)]},need with {NonTargets=[new(0,-1,-1)]},
            need with {Answers=[(3449,1)]},need with {Collisions=[3449]},need with {Parent=3458}})
            Check.Equal(0U,Plan(blocked));
        return Task.CompletedTask;
    }

    private static async Task PastMaterialCommit()
    {
        var f=await PastFixture("pm");
        var producer=f.Catalog.Get(100)! with {Rewards=[new(10164800,5)],RewardRows=[]};
        var consumer=producer with {Id=101,MinimumLevel=17,Kind=LocalQuestKind.Seeking,Rewards=[],Materials=[new(10164800,5)]};
        var catalog=new PastCatalog([producer,consumer],((ILocalPastQuestCatalog)f.Catalog).PastQuests);
        var token=new LocalItemTemplate(10164800,LocalItemKind.Stackable,177,232,ushort.MaxValue,3,0,1,ushort.MaxValue,new('B',64));
        var executor=new LocalQuestsExecutor(f.Store,catalog,new LocalGameplayRulesTests.ProgressionCatalog(),
            code=>code==token.TemplateId?token:null,new FoundationExecutor());
        async Task<LocalGameplayOutcome> Skip(bool preview=false)
        {
            var effect=await executor.ExecuteAsync(new LocalPastQuestsCommand(preview),f.Context(),default);
            using var prepared=effect.Prepared;
            var outcome=(LocalGameplayOutcome)(prepared?.Commit()??prepared?.Success??effect).Outcome!;
            if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;f.Replay=outcome.QuestReplay??f.Replay;}
            return outcome;
        }
        async Task Save(LocalAssetsSnapshot next)
        {
            using var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
            save.Commit();f.Account=save.ProposedAccount;f.Assets=save.ProposedAssets;
        }
        // 剩一格时只能放下 3 个，不能写入一半后把产出任务记为已完成。
        var filler=token with {TemplateId=10164767,StackLimit=1};
        uint count=(uint)(LocalItemRules.BagLastSlot(filler,f.Assets)-filler.FirstBagSlot);
        await Save(LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(filler,count,new(0,0))));
        string initial=f.Facts();
        Check.Equal(LocalGameplayStatus.Unchanged,(await Skip(true)).Result);
        Rejected(await Skip());
        Check.Equal(initial,f.Facts());
        var stored=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.True(stored.Items.All(i=>i.Template.TemplateId==filler.TemplateId)&&stored.Receipts.IsEmpty);
        await Save(LocalAssetsRules.Consume(f.Account,f.Assets,new LocalAssetDebit(stored.Items[0].InstanceId,1)));
        initial=f.Facts();
        f.Sql("CREATE TRIGGER past_material_fail BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'rollback'); END");
        try{Rejected(await Skip(),LocalGameplayStatus.PersistenceFailure);}
        finally{f.Sql("DROP TRIGGER past_material_fail");}
        Check.Equal(initial,f.Facts());
        Check.True((await f.Store.ReadAssetsAsync(f.Account,default)).Items.All(i=>i.Template.TemplateId!=token.TemplateId));
        var result=await Skip();
        Check.True(result is {Result:LocalGameplayStatus.Completed,QuestItemsChanged:true},result.Reason??result.Status);
        Check.True(f.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(100)&&!f.Account.Selected.Gameplay.Quests.Cleared.ContainsKey(101));
        Check.True(f.Assets.Items.Where(i=>i.Template.TemplateId==token.TemplateId).Select(i=>i.Count).Order().SequenceEqual(new uint[]{2,3}));
        var receipt=f.Assets.Receipts.Values.Single();
        Check.True(receipt.Key.StartsWith("past-quest-items:",StringComparison.Ordinal)&&receipt.Grants.Sum(g=>g.Granted)==5);
        long revision=f.Assets.Revision;
        await f.Reconnect(Guid.NewGuid());
        Check.True(await Skip() is {Result:LocalGameplayStatus.Unchanged,QuestItemsChanged:false});
        Check.Equal(revision,f.Assets.Revision);
        Check.True(f.Assets.Receipts.Count==1&&f.Assets.Items.Where(i=>i.Template.TemplateId==token.TemplateId).Sum(i=>i.Count)==5);
    }
}
