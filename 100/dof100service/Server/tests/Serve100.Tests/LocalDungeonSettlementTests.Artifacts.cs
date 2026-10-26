using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;
internal static partial class LocalDungeonSettlementTests
{
    private sealed class ArtifactCards : ILocalDungeonCardRewardCatalog
    {
        public string Hash=>new('A',64);
        public int Calls;
        public LocalDungeonCardRewardPlan Plan(LocalDungeonState run,uint weight)
        {Calls++;return ArtifactCardPlan();}
    }
    private static LocalDungeonCardRewardPlan ArtifactCardPlan()=>new(LocalDungeonCardArtifactRules.FreePolicy,new('A',64),37)
    {Artifact=new(new(64501,LocalSpecialItemKind.PetArtifact,29,45,1,ushort.MaxValue,new('A',64)){InitialSealed=true},123456789)};
    private static async Task<Fixture> ArtifactCardFixture(string name,ArtifactCards cards,Guid? owner=null)
    {
        var f=await Seed(name,owner:owner);await Kill(f,402);await Kill(f,403);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss(),rewards:cards)).Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play(),rewards:cards)).Result);
        await Execute(f,new LocalDungeonCardLayoutCommand(),rewards:cards);return f;
    }
    private static async Task FreeArtifactAtomic()
    {
        var cards=new ArtifactCards();var f=await ArtifactCardFixture("artifact-card",cards);
        string frozen=f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result;
        Sql(f.Path,"CREATE TRIGGER artifact_card_rollback BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'artifact card rollback'); END");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,Free(),rewards:cards)).Result);
        Check.Equal(0L,f.Assets.Gold);Check.True(f.Account.Selected!.Gameplay.SpecialAssets.Items.IsEmpty);
        Check.True(!f.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(f.Run)));
        Sql(f.Path,"DROP TRIGGER artifact_card_rollback");
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free(),rewards:cards)).Result);
        var item=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single();
        Check.True(item.InstanceId!=Guid.Empty&&item.Artifact!.DetailId!=Guid.Empty);
        Check.Equal((ushort)160,item.Slot);Check.Equal((byte)7,item.Location);Check.Equal((byte)1,item.Attributes.Binding);
        Check.Equal(123456789U,item.Attributes.QualitySeed);Check.Equal((ushort)45,item.Attributes.Durability);
        var claim=f.Assets.Receipts[LocalDungeonSettlementRules.FreeCardKey(f.Run)];
        Check.True(claim.Grants.IsEmpty);Check.True(LocalSpecialAssetsRules.Same(item,claim.SpecialGrants.Single()));
        long revision=f.Account.Selected.Revision;var changed=new CardRewards(99);
        await Execute(f,Free(true),rewards:changed);Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(37L,f.Assets.Gold);
        Check.Equal(0,changed.Calls.Count);Check.Equal(1,cards.Calls);Check.Equal(frozen,f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result);
        var moved=item with {Slot=161};var character=f.Account.Selected with {Gameplay=f.Account.Selected.Gameplay with {SpecialAssets=new([moved])}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await Execute(f,Free(),rewards:changed);Check.Equal((ushort)161,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single().Slot);
        Check.True(LocalDungeonSettlementRules.HasFreeCardClaim(f.Assets,f.Run,JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(frozen)!));
        var cold=new SqliteStateStore(f.Path);var actual=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(LocalSpecialAssetsRules.Same(moved,actual.Selected!.Gameplay.SpecialAssets.Items.Single()));
        var actualAssets=await cold.ReadAssetsAsync(actual,default);Check.True(LocalItemRules.SameAssets(f.Assets,actualAssets));
        var fullCards=new ArtifactCards();var full=await ArtifactCardFixture("artifact-card-full",fullCards);
        var grant=LocalGiftSpecialRewards.Artifact(ArtifactCardPlan().Artifact!.Template,DateTimeOffset.UnixEpoch,123456789);
        var profile=LocalSpecialAssetsRules.PlanGrant(full.Account.Selected!.Gameplay,Enumerable.Repeat(grant,56).ToImmutableArray());
        using(var write=await full.Store.PrepareGameplayChangeAsync(full.Account,full.Assets,full.Account.Selected with {Gameplay=profile},full.Assets,default))
        {write.Commit();full.Account=write.ProposedAccount;full.Assets=write.ProposedAssets;}
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(full,Free(),rewards:fullCards)).Result);
        Check.Equal(56,full.Account.Selected!.Gameplay.SpecialAssets.Items.Length);Check.Equal(0L,full.Assets.Gold);
        Check.True(!full.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(full.Run)));
    }
    private static async Task FreeArtifactUnknown()
    {
        var bootstrap=new SyntheticBootstrapExecutor();await using var owner=new GameSession(8,bootstrap);
        var cards=new ArtifactCards();var f=await ArtifactCardFixture("artifact-card-unknown",cards,owner.Id);
        var cause=new IOException("Synthetic artifact card COMMIT response lost");
        bootstrap.Fixture=f;bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,new UnknownStore(f.Store,cause),new FoundationExecutor(),cards);
        await owner.SubmitAsync(new SyntheticRetryBootstrapCommand());
        Exception? caught=null;try{await owner.SubmitAsync(Free());}catch(Exception error){caught=error;}
        Check.True(ReferenceEquals(cause,caught));Check.True(!owner.Snapshot.Active);
        Check.True(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SpecialAssets.Items.IsEmpty);
        var cold=new SqliteStateStore(f.Path);var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var assets=await cold.ReadAssetsAsync(account,default);Check.Equal(37L,assets.Gold);
        var granted=account.Selected!.Gameplay.SpecialAssets.Items.Single();Check.True(granted.InstanceId!=Guid.Empty);
        Check.True(LocalSpecialAssetsRules.Same(granted,assets.Receipts[LocalDungeonSettlementRules.FreeCardKey(f.Run)].SpecialGrants.Single()));
        f.Account=account;f.Assets=assets;
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free(),rewards:cards)).Result);
        Check.Equal(1,f.Account.Selected!.Gameplay.SpecialAssets.Items.Length);Check.Equal(37L,f.Assets.Gold);
    }
}
