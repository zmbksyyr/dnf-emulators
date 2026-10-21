using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Tests;
internal static class EquipmentDurabilityTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Equipment durability native one-byte C48 and exact instance-only decrement",WireAndRules);
        yield return("Equipment durability dedicated transaction rollback forged plan consecutive wear replay and cold restore",Storage);
    }
    private static async Task<(QuestCinematicTests.Fixture F,LocalDungeonState Run)> Create()
    {
        var f=await QuestCinematicTests.Fixture.Create("equipment-durability");
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [new LocalAssetGrant(EquipmentRepairTests.Template(30),1,new(123,10))],new(Gold:1000));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var worn=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>row with {Location=3,Slot=14}));
        using(var write=await f.Store.PrepareAssetsAsync(f.Account,f.Assets,worn,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var room=new LocalDungeonRoom(0,0,76126,[new(1,5,0)]);
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,2,[3u],
            new LocalDungeonDefinition(3,1,1,2,0,room)){RunId=Guid.NewGuid(),Room=room};
        return(f,run);
    }
    private static async Task WireAndRules()
    {
        Check.Equal((byte)18,LocalEquipmentDurabilityPackets.Read([18]));
        foreach(var bytes in new byte[][]{[],[18,0],[18,0,0]})Check.Throws<ProtocolException>(()=>LocalEquipmentDurabilityPackets.Read(bytes));
        var(f,run)=await Create();var before=LocalItemRules.All(f.Assets).Single();
        var plan=LocalEquipmentDurabilityRules.Plan(f.Account,f.Assets,new(324,14),run);
        var after=LocalItemRules.All(plan.Assets).Single();
        Check.True(LocalItemRules.Same(before,after with {Attributes=after.Attributes with {Durability=10}}));
        Check.Equal((ushort)9,after.Attributes.Durability);Check.Equal(f.Assets.Gold,plan.Assets.Gold);
        foreach(var invalidRun in new[]{run with {Epoch=run.Epoch+1},run with {Phase=LocalDungeonPhase.Loading},run with {RunId=Guid.Empty}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentDurabilityRules.Plan(f.Account,f.Assets,new(324,14),invalidRun));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentDurabilityRules.Plan(f.Account,f.Assets,new(324,15),run));
        var zero=LocalItemRules.WithItems(f.Assets,[before with {Attributes=before.Attributes with {Durability=0}}]);
        Check.True(ReferenceEquals(zero,LocalEquipmentDurabilityRules.Plan(f.Account with {Selected=f.Account.Selected! with {Weapon=zero.Equipped,Worn=zero.Worn}},zero,new(324,14),run).Assets));
    }
    private static async Task Storage()
    {
        var(f,run)=await Create();var before=f.Assets;
        var plan=LocalEquipmentDurabilityRules.Plan(f.Account,before,new(324,14),run);
        using(var abort=await f.Store.PrepareEquipmentDurabilityAsync(f.Account,before,plan,default)){}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        foreach(var forged in new[]{plan with {Assets=plan.Assets with {Gold=1}},plan with {Assets=LocalItemRules.WithItems(plan.Assets,
            LocalItemRules.All(plan.Assets).Select(row=>row with {Attributes=row.Attributes with {Durability=8}}))}})
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareEquipmentDurabilityAsync(f.Account,before,forged,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default);});
        f.Sql("CREATE TRIGGER reject_durability BEFORE UPDATE OF attributes_json ON local_item_assets BEGIN SELECT RAISE(ABORT,'wear rollback'); END");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.Store.PrepareEquipmentDurabilityAsync(f.Account,before,plan,default);write.Commit();});
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        f.Sql("DROP TRIGGER reject_durability");
        var executor=new LocalEquipmentDurabilityExecutor(f.Store,new FoundationExecutor());LocalEquipmentDurabilityReplay? replay=null;
        async Task<LocalEquipmentDurabilityOutcome> Apply(ushort seq)
        {
            var context=f.Context();var modules=context.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),run);
            if(replay is not null)modules=modules.SetItem(typeof(LocalEquipmentDurabilityReplay),replay);
            // Empty recovery remains installed after a previous dungeon return.
            modules=modules.SetItem(typeof(LocalTownRecovery),LocalTownRecovery.Empty);
            var effect=await executor.ExecuteAsync(new LocalEquipmentDurabilityCommand(seq,14),context with {Snapshot=context.Snapshot with {Modules=modules}},default);
            using var prepared=effect.Prepared;Check.True(prepared?.Commit() is null);
            var outcome=(LocalEquipmentDurabilityOutcome)(prepared?.Success.Outcome??effect.Outcome)!;
            if(outcome.Result==LocalEquipmentDurabilityStatus.Applied){f.Account=outcome.Account;f.Assets=outcome.Assets!;replay=outcome.Replay;}
            return outcome;
        }
        Check.Equal(LocalEquipmentDurabilityStatus.Applied,(await Apply(324)).Result);
        Check.Equal((ushort)9,LocalItemRules.All(f.Assets).Single().Attributes.Durability);long revision=f.Assets.Revision;
        Check.Equal(LocalEquipmentDurabilityStatus.Replay,(await Apply(324)).Result);Check.Equal(revision,f.Assets.Revision);
        Check.Equal(LocalEquipmentDurabilityStatus.Applied,(await Apply(325)).Result);
        Check.Equal((ushort)8,LocalItemRules.All(f.Assets).Single().Attributes.Durability);
        var oldAccount=f.Account;var saved=f.Assets;await f.Reconnect(Guid.NewGuid());
        Check.True(LocalItemRules.All(saved).All(old=>LocalItemRules.All(f.Assets).Any(row=>LocalItemRules.Same(old,row))));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var write=await f.Store.PrepareEquipmentDurabilityAsync(oldAccount,saved,
            LocalEquipmentDurabilityRules.Plan(oldAccount,saved,new(326,14),run),default);});
    }
}

