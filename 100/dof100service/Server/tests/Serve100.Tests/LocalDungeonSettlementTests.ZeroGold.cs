using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;
internal static partial class LocalDungeonSettlementTests
{
    private static LocalDungeonCardRewardCatalog ZeroGoldCatalog(bool items)=>LocalDungeonCardRewardCatalogTests.ZeroGoldCatalog(items);
    private static async Task ZeroGoldAtomic()
    {
        foreach(bool items in new[]{false,true})
        {
            var f=await Seed("zero-gold-"+items);await Kill(f,402);await Kill(f,403);
            var catalog=ZeroGoldCatalog(items);await Execute(f,Boss());
            Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play(),rewards:catalog)).Result);
            var key=LocalDungeonSettlementRules.ResultKey(f.Run);string frozen=f.Assets.Receipts[key].Result;
            var plan=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(frozen)!.FreeCardReward!;
            Check.Equal(0U,plan.Gold);Check.Equal(LocalDungeonSettlementRules.ZeroGoldFreePolicy,plan.Policy);
            Check.Equal(items?1:0,plan.Items.IsDefaultOrEmpty?0:plan.Items.Length);await Execute(f,new LocalDungeonCardLayoutCommand());
            long revision=f.Account.Selected!.Revision;
            Sql(f.Path,"CREATE TRIGGER zero_free_abort BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'zero free rollback'); END");
            Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,Free(items),rewards:catalog)).Result);
            Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(0L,f.Assets.Gold);
            Check.True(!f.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(f.Run)));
            Check.True(!LocalItemRules.All(await f.Store.ReadAssetsAsync(f.Account,default)).Any());
            Sql(f.Path,"DROP TRIGGER zero_free_abort");
            Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free(items),rewards:catalog)).Result);
            Check.Equal(revision+1,f.Account.Selected.Revision);Check.Equal(0L,f.Assets.Gold);
            Check.Equal(items?1:0,LocalItemRules.All(f.Assets).Count());
            Check.True(f.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(f.Run)));
            var replacement=new CardRewards(999);revision=f.Account.Selected.Revision;
            await Execute(f,Free(!items),rewards:replacement);Check.Equal(0,replacement.Calls.Count);
            Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(frozen,f.Assets.Receipts[key].Result);
            var cold=new SqliteStateStore(f.Path);var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            var assets=await cold.ReadAssetsAsync(account,default);Check.True(LocalItemRules.SameAssets(f.Assets,assets));
            Check.Equal(items?1:0,assets.Receipts[LocalDungeonSettlementRules.FreeCardKey(f.Run)].Grants.Length);
        }
    }
}
