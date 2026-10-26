using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;
internal static partial class LocalDungeonSettlementTests
{
    private static LocalDungeonPaidCardRewardPlan PaidArtifactPlan()=>new(LocalDungeonCardArtifactRules.PaidPolicy,new('A',64),20,0,[])
    {Artifact=ArtifactCardPlan().Artifact};
    private static async Task PaidArtifactAtomic()
    {
        foreach(bool freeFirst in new[]{false,true})
        {
            var cards=new PaidRewards(PaidArtifactPlan());var free=new CardRewards();
            var f=await PaidRewardFixture("paid-artifact-"+freeFirst,cards,free);
            if(freeFirst)await Execute(f,Free(),rewards:free,paidRewards:cards);
            long beforeGold=f.Assets.Gold;string frozen=f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result;
            Sql(f.Path,"CREATE TRIGGER paid_artifact_rollback BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'paid artifact rollback'); END");
            Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,Paid(),paidRewards:cards)).Result);
            Check.Equal(beforeGold,f.Assets.Gold);Check.True(f.Account.Selected!.Gameplay.SpecialAssets.Items.IsEmpty);
            Check.True(!f.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.PaidCardKey(f.Run)));
            Sql(f.Path,"DROP TRIGGER paid_artifact_rollback");cards.Reward=PaidPlan(9999);
            Check.Equal(LocalDungeonSettlementStatus.PaidCard,(await Execute(f,Paid(),paidRewards:cards)).Result);
            Check.Equal(beforeGold-20,f.Assets.Gold);var item=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single();
            Check.Equal((ushort)160,item.Slot);Check.Equal((byte)7,item.Location);Check.True(item.InstanceId!=Guid.Empty&&item.Artifact!.DetailId!=Guid.Empty);
            Check.Equal(123456789U,item.Attributes.QualitySeed);Check.Equal((byte)1,item.Attributes.Binding);
            var receipt=f.Assets.Receipts[LocalDungeonSettlementRules.PaidCardKey(f.Run)];
            Check.True(receipt.Grants.IsEmpty);Check.True(LocalSpecialAssetsRules.Same(item,receipt.SpecialGrants.Single()));
            Check.Equal(1U,JsonSerializer.Deserialize<LocalDungeonPaidCardReceiptResult>(receipt.Result)!.ItemCount);
            Check.Equal(frozen,f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result);
            var character=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {SpecialAssets=new([item with {Slot=161}])}};
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character,f.Assets,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            long revision=f.Account.Selected!.Revision;
            await Execute(f,Paid(),paidRewards:cards);Check.Equal(revision,f.Account.Selected!.Revision);Check.Equal(beforeGold-20,f.Assets.Gold);
            Check.Equal((ushort)161,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single().Slot);Check.Equal(1,cards.Calls.Count);
            if(!freeFirst)await Execute(f,Free(),rewards:free,paidRewards:cards);
            Check.Equal(117L,f.Assets.Gold);var cold=new SqliteStateStore(f.Path);
            var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            Check.Equal(item.InstanceId,account.Selected!.Gameplay.SpecialAssets.Items.Single().InstanceId);
            Check.Equal((ushort)161,account.Selected.Gameplay.SpecialAssets.Items.Single().Slot);
            Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(account,default)));
        }
        var fullCards=new PaidRewards(PaidArtifactPlan());var full=await PaidRewardFixture("paid-artifact-full",fullCards);
        var grant=LocalGiftSpecialRewards.Artifact(PaidArtifactPlan().Artifact!.Template,DateTimeOffset.UnixEpoch,123456789);
        var profile=LocalSpecialAssetsRules.PlanGrant(full.Account.Selected!.Gameplay,Enumerable.Repeat(grant,56).ToImmutableArray());
        using(var write=await full.Store.PrepareGameplayChangeAsync(full.Account,full.Assets,full.Account.Selected with {Gameplay=profile},full.Assets,default))
        {write.Commit();full.Account=write.ProposedAccount;full.Assets=write.ProposedAssets;}
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(full,Paid(),paidRewards:fullCards)).Result);
        Check.Equal(100L,full.Assets.Gold);Check.Equal(56,full.Account.Selected!.Gameplay.SpecialAssets.Items.Length);
        Check.True(!full.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.PaidCardKey(full.Run)));
        var poorCards=new PaidRewards(PaidArtifactPlan());var poor=await PaidRewardFixture("paid-artifact-poor",poorCards,wallet:19);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(poor,Paid(),paidRewards:poorCards)).Result);
        Check.Equal(19L,poor.Assets.Gold);Check.True(poor.Account.Selected!.Gameplay.SpecialAssets.Items.IsEmpty);
    }
    private static async Task PaidArtifactUnknown()
    {
        var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        var f=await Seed("paid-artifact-unknown",owner:owner.Id);var cards=new PaidRewards(PaidArtifactPlan());
        await Kill(f,402);await Kill(f,403);await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:100)));
        await Execute(f,Boss(),paidRewards:cards);await Execute(f,Play(),paidRewards:cards);await Execute(f,new LocalDungeonCardLayoutCommand(),paidRewards:cards);
        var cause=new IOException("Synthetic paid artifact COMMIT response lost");bootstrap.Fixture=f;
        bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,new UnknownStore(f.Store,cause),new FoundationExecutor(),null,cards);
        await owner.SubmitAsync(new SyntheticRetryBootstrapCommand());
        Exception? caught=null;try{await owner.SubmitAsync(Paid());}catch(Exception error){caught=error;}
        Check.True(ReferenceEquals(cause,caught));Check.True(!owner.Snapshot.Active);
        Check.True(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SpecialAssets.Items.IsEmpty);
        Check.Equal(100L,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
        var cold=new SqliteStateStore(f.Path);var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var assets=await cold.ReadAssetsAsync(account,default);Check.Equal(80L,assets.Gold);var item=account.Selected!.Gameplay.SpecialAssets.Items.Single();
        Check.True(LocalSpecialAssetsRules.Same(item,assets.Receipts[LocalDungeonSettlementRules.PaidCardKey(f.Run)].SpecialGrants.Single()));
        f.Account=account;f.Assets=assets;await Execute(f,Paid(),paidRewards:cards);
        Check.Equal(80L,f.Assets.Gold);Check.Equal(item.InstanceId,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single().InstanceId);
    }
}
