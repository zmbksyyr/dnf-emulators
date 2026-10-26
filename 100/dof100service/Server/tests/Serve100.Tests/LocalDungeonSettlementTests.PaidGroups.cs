using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;
internal static partial class LocalDungeonSettlementTests
{
    private static async Task NormalPaidGroupAtomic()
    {
        var f=await Seed("normal-paid-group");
        var template=LocalDungeonPaidCardRewardCatalogTests.GroupTemplate(limit:3);
        var catalog=LocalDungeonPaidCardRewardCatalogTests.GroupCatalog(f.Run.Definition!,limit:3);
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [LocalGiftBoxRules.Grant(template,2,DateTimeOffset.UnixEpoch)],new(Gold:1000)));
        var prior=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==222);
        await Kill(f,402);await Kill(f,403);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss(),paidRewards:catalog)).Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play(),paidRewards:catalog)).Result);
        await Execute(f,new LocalDungeonCardLayoutCommand(),paidRewards:catalog);
        string resultKey=LocalDungeonSettlementRules.ResultKey(f.Run),frozen=f.Assets.Receipts[resultKey].Result;
        var reward=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(frozen)!.PaidCardReward!;
        Check.Equal(5U,reward.Items.Single().Count);
        long revision=f.Account.Selected!.Revision,gold=f.Assets.Gold;
        Sql(f.Path,"CREATE TRIGGER group_paid_rollback BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'group paid rollback'); END");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,Paid(),paidRewards:catalog)).Result);
        Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(gold,f.Assets.Gold);
        Check.True(LocalItemRules.Same(prior,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==222)));
        Check.True(!f.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.PaidCardKey(f.Run)));
        Sql(f.Path,"DROP TRIGGER group_paid_rollback");
        Check.Equal(LocalDungeonSettlementStatus.PaidCard,(await Execute(f,Paid(),paidRewards:catalog)).Result);
        var received=LocalItemRules.All(f.Assets).Where(row=>row.Template.TemplateId==222).OrderBy(row=>row.Slot).ToArray();
        Check.Equal(3,received.Length);Check.Equal(7L,received.Sum(row=>(long)row.Count));
        Check.True(received.All(row=>row.Count<=3));Check.Equal(3U,received.Single(row=>row.InstanceId==prior.InstanceId).Count);
        Check.Equal(gold-reward.Cost,f.Assets.Gold);
        var receipt=f.Assets.Receipts[LocalDungeonSettlementRules.PaidCardKey(f.Run)];
        Check.Equal(3,receipt.Grants.Length);Check.Equal(5L,receipt.Grants.Sum(row=>(long)row.Granted));
        var result=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(frozen)!;
        Check.True(LocalDungeonSettlementRules.HasPaidCardClaim(f.Assets,f.Run,result));
        long committedRevision=f.Account.Selected.Revision,committedGold=f.Assets.Gold;
        var changed=LocalDungeonPaidCardRewardCatalogTests.GroupCatalog(f.Run.Definition!,333,8,3);
        for(int replay=0;replay<2;replay++)
        {
            if(replay==1)f.Settlement=f.Settlement! with {PaidCardRevealed=false};
            await Execute(f,Paid(),paidRewards:changed);
            Check.Equal(committedRevision,f.Account.Selected.Revision);Check.Equal(committedGold,f.Assets.Gold);
            Check.True(!LocalItemRules.All(f.Assets).Any(row=>row.Template.TemplateId==333));
            foreach(var item in received)Check.True(LocalItemRules.Same(item,LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==item.InstanceId)));
            Check.Equal(receipt.Result,f.Assets.Receipts[receipt.Key].Result);Check.Equal(frozen,f.Assets.Receipts[resultKey].Result);
        }
        var cold=new SqliteStateStore(f.Path);var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var assets=await cold.ReadAssetsAsync(account,default);
        Check.True(LocalItemRules.SameAssets(f.Assets,assets));Check.True(LocalDungeonSettlementRules.HasPaidCardClaim(assets,f.Run,result));
    }
}
