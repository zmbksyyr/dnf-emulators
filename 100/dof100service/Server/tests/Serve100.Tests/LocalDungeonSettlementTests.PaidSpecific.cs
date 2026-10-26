using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;
internal static partial class LocalDungeonSettlementTests
{
    private static Task SpecificPaidCardAtomic()=>PaidStackableAtomic(false);
    private static Task RandomPaidStackableAtomic()=>PaidStackableAtomic(true);
    private static async Task PaidStackableAtomic(bool randomSource)
    {
        var f=await Seed(randomSource?"random-paid-stackable":"specific-paid-card");
        const string hash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        string common="[gold drop ref table]\n"+string.Join(' ',Enumerable.Range(1,100).Select(level=>$"{level} 40 0"));
        string clear="[drop kind prob]\n0 10000\n[drop prob count]\n1\n[drop prob]\n`default` 1 100 0 0 `event` 1 100 0 0\n[/drop prob]\n"
            +"[drop item type prob]\n0 10000 0 0\n[dungeon difficulty drop bonusrate]\n0 0 0 0 0\n"
            +"[basis of rarity dicision]\n1000000 1000000 1000000 1000000 1000001 1000002 1000003 1000004\n"
            +"[gold card create rate]\n0\n[gold card cost table]\n"+string.Join(' ',Enumerable.Range(1,100).Select(level=>$"{level} 20"))
            +"\n[/gold card cost table]\n[item drop ref table]\n"+string.Join(' ',Enumerable.Range(1,100).Select(level=>$"{level} 7 3"));
        LocalItemTemplate Template(uint id)=>new(id,LocalItemKind.Stackable,9,64,ushort.MaxValue,100,0,1,ushort.MaxValue,hash);
        LocalDungeonPaidCardRewardCatalog Catalog(uint id)
        {
            if(randomSource)
            {
                string random=clear.Replace("[drop kind prob]\n0 10000","[drop kind prob]\n10000 0",StringComparison.Ordinal)
                    .Replace("`event` 1 100 0 0","`event` 1 100 10000 0",StringComparison.Ordinal)
                    .Replace("0 10000 0 0\n[dungeon difficulty","10000 0 0 0\n[dungeon difficulty",StringComparison.Ordinal)
                    .Replace("[gold card create rate]\n0","[gold card create rate]\n1",StringComparison.Ordinal);
                return LocalDungeonPaidCardRewardCatalog.ParseNative(common,random,hash,hash,
                    [new(id,1,1,0,1,hash,Template(id),false)],[f.Run.Definition!]);
            }
            var source=LocalDungeonSpecificCardSource.Parse([(f.Run.Definition!.Id,"[item]\n"+id+" 100\n[/item]",hash)],[Template(id)]);
            var equipment=PaidItem().Template;
            return LocalDungeonPaidCardRewardCatalog.ParseNative(common,clear,hash,hash,
                [new(811,1,1,0,1,equipment.ResourceHash,equipment)],[f.Run.Definition!],specificItems:source);
        }
        var catalog=Catalog(222);
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [LocalGiftBoxRules.Grant(Template(222),2,DateTimeOffset.UnixEpoch)],new(Gold:100)));
        var priorItem=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==222);
        await Kill(f,402);await Kill(f,403);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss(),paidRewards:catalog)).Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play(),paidRewards:catalog)).Result);
        await Execute(f,new LocalDungeonCardLayoutCommand(),paidRewards:catalog);
        string resultKey=LocalDungeonSettlementRules.ResultKey(f.Run),frozen=f.Assets.Receipts[resultKey].Result;
        long revision=f.Account.Selected!.Revision;long gold=f.Assets.Gold;
        Sql(f.Path,"CREATE TRIGGER specific_paid_rollback BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'specific paid rollback'); END");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,Paid(),paidRewards:catalog)).Result);
        Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(gold,f.Assets.Gold);
        Check.True(LocalItemRules.Same(priorItem,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==222)));
        Check.True(!f.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.PaidCardKey(f.Run)));
        Check.Equal(frozen,f.Assets.Receipts[resultKey].Result);
        Sql(f.Path,"DROP TRIGGER specific_paid_rollback");
        Check.Equal(LocalDungeonSettlementStatus.PaidCard,(await Execute(f,Paid(),paidRewards:catalog)).Result);
        var received=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==222);
        Check.Equal(3U,received.Count);Check.Equal(priorItem.InstanceId,received.InstanceId);Check.Equal(gold-20,f.Assets.Gold);
        long committedRevision=f.Account.Selected.Revision;long committedGold=f.Assets.Gold;
        string receipt=f.Assets.Receipts[LocalDungeonSettlementRules.PaidCardKey(f.Run)].Result;
        var changed=Catalog(333);
        for(int replay=0;replay<2;replay++)
        {
            if(replay==1)f.Settlement=f.Settlement! with {PaidCardRevealed=false};
            await Execute(f,Paid(),paidRewards:changed);
            Check.Equal(committedRevision,f.Account.Selected.Revision);Check.Equal(committedGold,f.Assets.Gold);
            Check.True(LocalItemRules.Same(received,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==222)));
            Check.True(!LocalItemRules.All(f.Assets).Any(row=>row.Template.TemplateId==333));
            Check.Equal(receipt,f.Assets.Receipts[LocalDungeonSettlementRules.PaidCardKey(f.Run)].Result);
            Check.Equal(frozen,f.Assets.Receipts[resultKey].Result);
        }
        var cold=new SqliteStateStore(f.Path);var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var assets=await cold.ReadAssetsAsync(account,default);
        Check.True(LocalItemRules.SameAssets(f.Assets,assets));
        Check.Equal(received.InstanceId,LocalItemRules.All(assets).Single(row=>row.Template.TemplateId==222).InstanceId);
    }
}
