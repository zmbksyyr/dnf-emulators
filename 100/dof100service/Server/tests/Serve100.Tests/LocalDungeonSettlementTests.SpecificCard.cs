using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;
internal static partial class LocalDungeonSettlementTests
{
    private static async Task SpecificFreeCardAtomic()
    {
        var f=await Seed("specific-free-card");
        const string sourceHash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        const string clearHash="BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
        const string clear="[drop kind prob]\n0 10000\n[drop item type prob]\n0 10000 0 0\n[dungeon difficulty drop bonusrate]\n0 0 0 0 0\n[dungeon difficulty gold drop bonusrate]\n1 1 1 1 1";
        LocalDungeonCardRewardCatalog Catalog(uint id)
        {
            var item=new LocalItemTemplate(id,LocalItemKind.Stackable,9,64,ushort.MaxValue,100,0,1,ushort.MaxValue,sourceHash);
            var pool=LocalDungeonSpecificCardSource.Parse([(f.Run.Definition!.Id,"[item]\n"+id+" 100\n[/item]",sourceHash)],[item]);
            return LocalDungeonCardRewardCatalog.ParseNative("[gold drop ref table]\n1 40 0\n",clear,sourceHash,clearHash,specificItems:pool);
        }
        var catalog=Catalog(222);await Kill(f,402);await Kill(f,403);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss(),rewards:catalog)).Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play(),rewards:catalog)).Result);
        await Execute(f,new LocalDungeonCardLayoutCommand(),rewards:catalog);
        string resultKey=LocalDungeonSettlementRules.ResultKey(f.Run),frozen=f.Assets.Receipts[resultKey].Result;
        long revision=f.Account.Selected!.Revision;
        Sql(f.Path,"CREATE TRIGGER specific_card_rollback BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'specific card rollback'); END");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,Free(),rewards:catalog)).Result);
        Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(0L,f.Assets.Gold);
        Check.True(!LocalItemRules.All(f.Assets).Any(row=>row.Template.TemplateId==222));
        Check.True(!f.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(f.Run)));
        Check.Equal(frozen,f.Assets.Receipts[resultKey].Result);
        Sql(f.Path,"DROP TRIGGER specific_card_rollback");
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free(),rewards:catalog)).Result);
        var received=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==222);
        Check.Equal(1U,received.Count);Check.True(received.InstanceId!=Guid.Empty);Check.True(f.Assets.Gold>0);
        long committedRevision=f.Account.Selected.Revision;long gold=f.Assets.Gold;
        string receipt=f.Assets.Receipts[LocalDungeonSettlementRules.FreeCardKey(f.Run)].Result;
        var changed=Catalog(333);
        foreach(bool replay in new[]{false,true})
        {
            await Execute(f,Free(replay),rewards:changed);
            Check.Equal(committedRevision,f.Account.Selected.Revision);Check.Equal(gold,f.Assets.Gold);
            Check.True(LocalItemRules.Same(received,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==222)));
            Check.True(!LocalItemRules.All(f.Assets).Any(row=>row.Template.TemplateId==333));
            Check.Equal(receipt,f.Assets.Receipts[LocalDungeonSettlementRules.FreeCardKey(f.Run)].Result);
            Check.Equal(frozen,f.Assets.Receipts[resultKey].Result);
        }
        var cold=new SqliteStateStore(f.Path);var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var assets=await cold.ReadAssetsAsync(account,default);
        Check.True(LocalItemRules.SameAssets(f.Assets,assets));
        Check.Equal(received.InstanceId,LocalItemRules.All(assets).Single(row=>row.Template.TemplateId==222).InstanceId);
    }
}
