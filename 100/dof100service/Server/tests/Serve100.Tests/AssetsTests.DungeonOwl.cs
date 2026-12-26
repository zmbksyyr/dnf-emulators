using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class AssetsTests
{
    private static async Task DungeonOwlCargo()
    {
        var potion=await PotionTests.Fixture.Create();
        var f=potion.F;
        var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(CashOwlPurchaseTests.Template(),1,new(0,0)));
        next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(i=>i.Template.TemplateId==51?i with {Slot=80}:i));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var room=new LocalDungeonRoom(0,0,1,[]);
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,
            1,[],new(1,1,0,0,0,room){ResourceHash=PotionTests.Hash})
            {RunId=Guid.NewGuid(),Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        var executor=new LocalAssetsExecutor(f.Store,new FoundationExecutor());
        async Task Apply(SessionCommand command,LocalAssetsStatus expected)
        {
            var result=await executor.ExecuteAsync(command,potion.Context(),default);
            using var write=result.Prepared;
            var outcome=(LocalAssetsOutcome)(write is null?result:write.Commit()??write.Success).Outcome!;
            Check.True(outcome.Result==expected,outcome.Reason??outcome.Status);
            if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;}
            else Check.True(outcome.StateChanges.IsEmpty);
        }
        var deposit=new LocalAssetMove(40,0,65,10,3,2,ushort.MaxValue,0,0,uint.MaxValue,0,0);
        var move=new LocalAssetsMoveCommand(deposit);
        var sort=new LocalInventorySortCommand(2,0);
        var cargoSort=new LocalInventorySortCommand(20,0){List=2};
        potion.Run=run with {Phase=LocalDungeonPhase.Loading};
        await Apply(sort,LocalAssetsStatus.Rejected);
        await potion.Apply(LocalPotionStatus.Rejected,potion.Request(51));
        potion.Run=run;
        await Apply(move,LocalAssetsStatus.Rejected);
        await Apply(cargoSort,LocalAssetsStatus.Rejected);
        await Apply(sort,LocalAssetsStatus.Sorted);
        Check.Equal((ushort)69,potion.Request(51).Slot);
        await potion.Apply(LocalPotionStatus.Rejected,potion.Request(51) with {Slot=65});
        var opened=await potion.Apply(LocalPotionStatus.Used,potion.Request(51));
        potion.Run=opened.SummonRun!;
        Check.True(potion.Run.CargoOwl is not null);
        Check.Equal(1u,potion.Count(51));
        Check.Equal(potion.Now+3000,f.Account.Selected!.Gameplay.PotionCooldowns["group:70"]);
        await potion.Apply(LocalPotionStatus.Rejected,potion.Request(51,322));
        await Apply(new LocalAssetsMoveCommand(deposit with {DestinationList=12}),LocalAssetsStatus.Rejected);
        var original=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==10);
        await Apply(move,LocalAssetsStatus.Moved);
        await Apply(move,LocalAssetsStatus.Replayed);
        var stored=LocalItemRules.All(f.Assets).Single(x=>x.InstanceId==original.InstanceId);
        Check.True(stored is {Location:2,Slot:0,Count:3});
        var full=f.Assets with {PersonalCargoCapacity=1};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanContainerMove(f.Account,full,
            deposit with {SourceSlot=66,SourceTemplate=11}));
        await Apply(cargoSort,LocalAssetsStatus.Sorted);
        await Apply(sort,LocalAssetsStatus.Sorted);
        var withdraw=new LocalAssetsMoveCommand(new(41,2,0,10,3,0,ushort.MaxValue,0,0,uint.MaxValue,0,0));
        potion.Run=opened.SummonRun! with {DeathCycle=1};
        await Apply(withdraw,LocalAssetsStatus.Rejected);
        potion.Run=opened.SummonRun! with {RunId=Guid.NewGuid()};
        await Apply(withdraw,LocalAssetsStatus.Rejected);
        potion.Run=run;
        await Apply(withdraw,LocalAssetsStatus.Rejected);
        potion.Run=opened.SummonRun;
        await Apply(withdraw,LocalAssetsStatus.Moved);
        var loaded=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.True(LocalItemRules.All(loaded).Single(x=>x.Template.TemplateId==10) is {Location:0,Count:3} returned
            &&returned.InstanceId==original.InstanceId);
        Check.Equal(1u,potion.Count(51));
    }
}
