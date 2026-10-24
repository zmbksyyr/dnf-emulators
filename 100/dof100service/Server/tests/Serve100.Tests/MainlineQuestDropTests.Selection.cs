using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class MainlineQuestDropTests
{
    private static string SelectionText()=>Text().Replace("`[epic]`","`[side]`",StringComparison.Ordinal)
        +$"[reward type]\n`[item]`\n[reward int data]\n{Item+10} `[job]` 0 1 1\n[/reward int data]\n"
        +$"[reward selection int data]\n{Item+11} `[job]` 1 0 1\n{Item+12} `[job]` 0 0 1\n{Item+13} `[job]` 0 0 2\n[/reward selection int data]\n";

    private static async Task SelectionRows()
    {
        var f=await Fixture.Create(selection:true);var c=f.Account.Selected!;var q=f.Quest;
        Check.Equal(3,q.SelectionRewardRows.Length);Check.Equal(1,q.DropRules.Length);
        // The first visible reward for job0 is raw row1, not filtered row0.
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Rewards(c,q,0));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Rewards(c,q));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Rewards(c,q,3));
        Check.Equal(new LocalQuestItemRequirement(Item+12,1),LocalQuestsRules.Rewards(c,q,1).Single());
        Check.Equal(new LocalQuestItemRequirement(Item+13,2),LocalQuestsRules.Rewards(c,q,2).Single());
        var advanced=c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {GrowType=0x31}}};
        Check.Equal(new LocalQuestItemRequirement(Item+10,1),LocalQuestsRules.Rewards(advanced,q).Single());
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Rewards(advanced,q,1));
        var mixed=q with {RewardRows=[new(new(Item+10,1))]};
        Check.True(LocalQuestsRules.Rewards(c,mixed,1).SequenceEqual(new LocalQuestItemRequirement[]{new(Item+10,1),new(Item+12,1)}));
        foreach(string invalid in new[]{SelectionText().Replace($"{Item+11} `[job]` 1 0 1","0 0",StringComparison.Ordinal),
            SelectionText().Replace("`[job]` 1 0","`[job]` 16 0",StringComparison.Ordinal),
            SelectionText().Replace("[/reward selection int data]","",StringComparison.Ordinal),
            SelectionText()+"[reward selection int data]\n1 1\n[/reward selection int data]\n",
            SelectionText()+"[event]\n1\n",SelectionText()+"[main quest]\n100\n"})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(6405,invalid));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(6394,SelectionText()));
        Check.True(LocalQuestCatalog.Parse(3229,Text()+"[reward selection int data]\n[/reward selection int data]\n").SelectionRewardRows.IsEmpty);
        // Exact native body: echo34, quest6405, original selection1, multiplier1, FFFF.
        var wire=LocalQuestsPackets.ReadComplete(new byte[]{34,0,5,25,1,0,1,0,255,255});
        Check.Equal((ushort)6405,wire.Id);Check.Equal((ushort)1,wire.Selection);
    }

    private static async Task SelectionClaims()
    {
        var f=await Fixture.Create(selection:true);await f.Kill();
        LocalItemTemplate Award(uint id)=>Template(id) with {FirstBagSlot=65,LastBagSlot=120};
        var executor=new LocalQuestsExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),
            id=>id==Item?Template():id>=Item+10&&id<=Item+13?Award(id):null,new FoundationExecutor());
        async Task<LocalGameplayOutcome> Execute(LocalQuestCompleteCommand command)
        {
            var effect=await executor.ExecuteAsync(command,f.Context(false),default);
            if(effect.Prepared is null)return (LocalGameplayOutcome)effect.Outcome!;
            using(effect.Prepared)
            {
                Check.True(effect.Prepared.Commit() is null);var result=(LocalGameplayOutcome)effect.Prepared.Success.Outcome!;
                f.Account=result.Account;f.Assets=result.Assets!;return result;
            }
        }
        foreach(ushort selection in new ushort[]{0,3,ushort.MaxValue})
            Check.Equal(LocalGameplayStatus.Rejected,(await Execute(new(6405,selection))).Result);
        var claim=new LocalQuestCompleteCommand(6405,2);
        var filler=Award(Item+20) with {StackLimit=1};
        uint capacity=checked((uint)(LocalItemRules.BagLastSlot(filler,f.Assets)-filler.FirstBagSlot+1));
        await f.Save(f.Account.Selected!,LocalAssetsRules.PlanChange(f.Account,f.Assets,[],[new(filler,capacity,new(0,0))],new()));
        Check.Equal(LocalGameplayStatus.Rejected,(await Execute(claim)).Result);
        Check.Equal(2U,(await f.Store.ReadAssetsAsync(f.Account,default)).Items.Single(i=>i.Template.TemplateId==Item).Count);
        Check.True(!f.Assets.Receipts.ContainsKey("quest:6405"));
        await f.Save(f.Account.Selected!,LocalAssetsRules.PlanChange(f.Account,f.Assets,
            f.Assets.Items.Where(i=>i.Template.TemplateId==Item+20).Select(i=>new LocalAssetDebit(i.InstanceId,i.Count)).ToImmutableArray(),[],new()));
        long before=f.Assets.Revision;
        var preview=await executor.ExecuteAsync(claim,f.Context(false),default);Check.True(preview.Prepared is not null);preview.Prepared!.Dispose();
        Check.Equal(before,(await f.Store.ReadAssetsAsync(f.Account,default)).Revision);
        f.Sql("CREATE TRIGGER reject_selection_claim BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'selection rollback'); END");
        try{Check.Equal(LocalGameplayStatus.PersistenceFailure,(await Execute(claim)).Result);}
        finally{f.Sql("DROP TRIGGER reject_selection_claim");}
        Check.Equal(2U,(await f.Store.ReadAssetsAsync(f.Account,default)).Items.Single().Count);
        Check.Equal(LocalGameplayStatus.Completed,(await Execute(claim)).Result);
        var item=f.Assets.Items.Single();Check.Equal(Item+13,item.Template.TemplateId);Check.Equal(2U,item.Count);
        Check.True(!f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(6405));
        var receipt=f.Assets.Receipts["quest:6405"];
        Check.Equal((ushort)2,JsonSerializer.Deserialize<LocalQuestCompleteCommand>(receipt.Input)!.Selection);
        var reopened=new SqliteStateStore(f.File);await reopened.InitializeLocalEntryAsync(default);
        Check.Equal(item.InstanceId,(await reopened.ReadAssetsAsync(f.Account,default)).Items.Single().InstanceId);
        Check.Equal(LocalGameplayStatus.Completed,(await Execute(claim)).Result);Check.Equal(item.InstanceId,f.Assets.Items.Single().InstanceId);
        Check.Equal(LocalGameplayStatus.Rejected,(await Execute(claim with {Selection=1})).Result);
        Check.Equal(receipt.Revision,f.Assets.Revision);
    }

    private static Task ActualSelectionQuest()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var quests=new LocalQuestCatalog(provider);quests.Prepare([6405]);var q=quests.Get(6405)!;
        Check.True(q.UnsupportedReason is null);Check.Equal(5,q.DropRules.Length);
        Check.True(q.DropRules.All(r=>r.Template==10311102&&r.Count==1&&r.Rate==100&&r.MaximumHeld==5));
        Check.Equal(new LocalQuestItemRequirement(10311102,3),q.Materials.Single());
        Check.Equal(62,q.RewardRows.Length);Check.Equal(60,q.SelectionRewardRows.Length);
        var ids=q.RewardRows.Concat(q.SelectionRewardRows).Select(r=>r.Item.Template).Distinct().ToArray();
        Check.True(ids.All(id=>quests.RewardTemplateIds.Contains(id)));
        var gifts=new LocalPvfGiftBoxCatalog(provider);gifts.Prepare(ids);
        var items=new LocalPvfItemTemplates(provider);items.RegisterGiftTemplates(gifts.Templates.Values);items.Prepare(ids.Append(10311102U));
        foreach(uint id in ids)Check.True(items.Get(id) is {Kind:LocalItemKind.Stackable,FirstBagSlot:65,LastBagSlot:120});
        Check.True(items.Get(10311102) is {Kind:LocalItemKind.Stackable,FirstBagSlot:177,LastBagSlot:232});
        return Task.CompletedTask;
    }
}
