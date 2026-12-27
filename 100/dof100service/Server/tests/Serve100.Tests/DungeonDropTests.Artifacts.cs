using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;
internal static partial class DungeonDropTests
{
    private static LocalDungeonDropReward ArtifactReward=>new(0,null,123456789,45)
        {Artifact=new(64501,LocalSpecialItemKind.PetArtifact,29,45,1,ushort.MaxValue,new('A',64)){InitialSealed=true}};
    private static async Task ArtifactPickup()
    {
        var f=await Fixture.Create("artifact",[ArtifactReward]);var drop=f.Run.GroundDrops.Values.Single();
        var command=Pickup(drop.ObjectKey);long revision=f.Account.Selected!.Revision;
        var abandoned=await f.Execute(command);Check.True(abandoned.Prepared is not null,((LocalDungeonPickupOutcome?)abandoned.Outcome)?.Reason??"Pickup preparation missing");abandoned.Prepared!.Dispose();
        Check.True((await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Selected!.Gameplay.SpecialAssets.Items.IsEmpty);
        Sql(f.File,"CREATE TRIGGER reject_artifact BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'synthetic artifact failure'); END");
        Rejected(await f.Execute(command));Sql(f.File,"DROP TRIGGER reject_artifact");
        Check.Equal(revision,f.Account.Selected.Revision);Check.Equal(1,(await f.Store.ReadAssetsAsync(f.Account,default)).Receipts.Count);
        await f.Commit(command);var item=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single();
        Check.True(item.InstanceId!=Guid.Empty&&item.Artifact!.DetailId!=Guid.Empty&&item.InstanceId!=item.Artifact.DetailId);
        Check.Equal((byte)7,item.Location);Check.Equal((ushort)160,item.Slot);Check.Equal(123456789U,item.Attributes.QualitySeed);
        Check.Equal((byte)0,item.Attributes.Binding);Check.Equal((byte)0,item.Core153[13]);Check.True(f.Assets.Items.IsEmpty&&f.Assets.Weapons.IsEmpty);
        string key=LocalDungeonDropRules.PickupKey(f.Run,f.Run.Room!,drop.ObjectKey);
        Check.True(LocalSpecialAssetsRules.Same(item,f.Assets.Receipts[key].SpecialGrants.Single()));
        Check.True(f.Assets.Receipts[key].Grants.IsEmpty);
        var restored=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(LocalSpecialAssetsRules.Same(item,restored.Selected!.Gameplay.SpecialAssets.Items.Single()));
        var moved=item with {Slot=161};var c=f.Account.Selected! with {Gameplay=f.Account.Selected.Gameplay with {SpecialAssets=new([moved])}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,c,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var replay=(LocalDungeonPickupOutcome)(await f.Execute(command)).Outcome!;
        Check.Equal(LocalDungeonPickupStatus.Replay,replay.Result);Check.True(replay.StateChanges.IsEmpty);
        Check.Equal((ushort)160,replay.SpecialGranted!.Slot);Check.Equal((ushort)161,replay.Account.Selected!.Gameplay.SpecialAssets.Items.Single().Slot);
        var full=await Fixture.Create("artifact-full",[ArtifactReward]);
        var grant=LocalGiftSpecialRewards.Artifact(ArtifactReward.Artifact!,DateTimeOffset.UnixEpoch,123456789);
        var filled=LocalSpecialAssetsRules.PlanGrant(full.Account.Selected!.Gameplay,Enumerable.Repeat(grant,56).ToImmutableArray());
        using(var write=await full.Store.PrepareGameplayChangeAsync(full.Account,full.Assets,full.Account.Selected with {Gameplay=filled},full.Assets,default))
        {write.Commit();full.Account=write.ProposedAccount;full.Assets=write.ProposedAssets;}
        Rejected(await full.Execute(Pickup(full.Run.GroundDrops.Keys.Single())));
        Check.Equal(56,full.Account.Selected!.Gameplay.SpecialAssets.Items.Length);Check.Equal(1,full.Run.GroundDrops.Count);
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateReward(ArtifactReward with {Gold=1}));
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateReward(ArtifactReward with {StackCount=2}));
        Check.Throws<InvalidDataException>(()=>LocalDungeonDropRules.ValidateReward(ArtifactReward with {Artifact=ArtifactReward.Artifact! with {DailyDeletion=true}}));
    }
    private static async Task ArtifactReceiptIdentity()
    {
        var f=await Fixture.Create("artifact-receipt",[ArtifactReward]);
        var command=Pickup(f.Run.GroundDrops.Keys.Single());
        string acquired=LocalDungeonDropRules.PickupKey(f.Run,f.Run.Room!,command.ObjectKey);
        string historical=f.Assets.Receipts.Keys.Single();
        foreach(string key in new[]{acquired,historical})
        {
            var store=new PreparedPickupStore(f.Store,write=>new ChangedReceiptWrite(write,key));
            var result=await new LocalDungeonPickupExecutor(store,new FoundationExecutor(),f.Clock).ExecuteAsync(command,f.Context(),default);
            Rejected(result);
            Check.Equal(key==acquired?"Prepared receipt differs from its actual special inventory identities"
                :"Prepared gameplay changes its frozen asset plan",((LocalDungeonPickupOutcome)result.Outcome!).Reason);
            Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
        }
        await f.Commit(command);
        Check.Equal(2,f.Assets.Receipts.Count);
        Check.True(LocalSpecialAssetsRules.Same(f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(),
            f.Assets.Receipts[acquired].SpecialGrants.Single()));
    }
    private sealed class ChangedReceiptWrite(IPreparedLocalAssetsWrite actual,string key) : IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;
        public LocalAssetsSnapshot ProposedAssets {get;}=Replace(actual.ProposedAssets,key);
        private static LocalAssetsSnapshot Replace(LocalAssetsSnapshot assets,string key)
        {
            var row=assets.Receipts[key];
            var changed=row.SpecialGrants.IsDefault?row with {Result=row.Result+" "}
                :row with {SpecialGrants=[row.SpecialGrants.Single() with {InstanceId=Guid.NewGuid()}]};
            return assets with {Receipts=assets.Receipts.SetItem(key,changed)};
        }
        public void Commit()=>throw new InvalidOperationException("A substituted receipt cannot commit");
        public void Dispose()=>actual.Dispose();
    }
    private static Task ArtifactReceiptSeals()
    {
        foreach(bool sealedItem in new[]{false,true})
        {
            var template=ArtifactReward.Artifact! with {InitialSealed=sealedItem};
            var reward=new LocalDungeonCardRewardPlan(LocalDungeonCardArtifactRules.FreePolicy,new('B',64),17,[]){Artifact=new(template,123456789)};
            var profile=LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,
                [LocalGiftSpecialRewards.Artifact(template,DateTimeOffset.UnixEpoch,123456789)]);
            var row=profile.MaterializeSpecialAssets(Guid.NewGuid,()=>1U).SpecialAssets.Items.Single();
            Check.Equal((byte)0,row.Attributes.Binding);
            LocalDungeonCardArtifactRules.ValidateReceipt(reward,[row]);
            var bound=row with {Attributes=row.Attributes with {Binding=1},Core153=row.Core153.SetItem(13,(byte)1)};
            // 旧回执保留的封装标记仍有效；本来就不封装的装备不能凭空带上封装。
            if(sealedItem)LocalDungeonCardArtifactRules.ValidateReceipt(reward,[bound]);
            else Check.Throws<InvalidDataException>(()=>LocalDungeonCardArtifactRules.ValidateReceipt(reward,[bound]));
            var other=row with {Attributes=row.Attributes with {QualitySeed=123456788}};
            Check.Throws<InvalidDataException>(()=>LocalDungeonCardArtifactRules.ValidateReceipt(reward,[other]));
        }
        return Task.CompletedTask;
    }
    private static async Task ArtifactUnknownCommit()
    {
        string path=PathFor("artifact-unknown");var store=new SqliteStateStore(path);var fault=new IOException("Synthetic lost artifact commit response");
        var bootstrap=new Bootstrap();await using var owner=new GameSession(4,new LocalDungeonPickupExecutor(new PreparedPickupStore(store,write=>new CommitLostWrite(write,fault)),bootstrap));
        var f=await Fixture.Create("artifact-unknown",[ArtifactReward],owner.Id,store,path);bootstrap.Fixture=f;
        await owner.SubmitAsync(new ObserveFrameCommand("SyntheticDungeonDropBootstrap"));
        Exception? caught=null;try{await owner.SubmitAsync(Pickup(f.Run.GroundDrops.Keys.Single()));}catch(Exception e){caught=e;}
        Check.True(ReferenceEquals(fault,caught));Check.True(!owner.Snapshot.Active);
        Check.True(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SpecialAssets.Items.IsEmpty);
        var reopened=new SqliteStateStore(path);await reopened.InitializeLocalEntryAsync(default);
        var actual=await reopened.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var assets=await reopened.ReadAssetsAsync(actual,default);Check.Equal(1,actual.Selected!.Gameplay.SpecialAssets.Items.Length);
        var receipt=assets.Receipts.Single(p=>p.Key.StartsWith("dungeon-pickup:")).Value;
        Check.True(LocalSpecialAssetsRules.Same(actual.Selected.Gameplay.SpecialAssets.Items.Single(),receipt.SpecialGrants.Single()));
        Check.Equal(2,assets.Receipts.Count);
    }
}
