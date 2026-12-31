using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class AssetsTests
{
    private static Task InventorySortRules()
    {
        var account=Account(null);
        var template=new LocalItemTemplate(123,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,1,new('A',64));
        LocalItemAsset Stack(ushort slot,uint count=1,bool locked=false)=>new(Guid.NewGuid(),template,count,0,slot,
            new(0,0,Binding:1,ExpiresAt:2000000000,Locked:locked),Raw(),[1,2,3]);
        var quick=Stack(3,2);var locked=Stack(66,4,true);var a=Stack(78,6);var b=Stack(95,8);
        var cargo=Stack(20) with {Location=2};
        var weapon=new LocalWeaponAsset(Weapon(),0,45,Raw());
        var before=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[weapon]){Items=[quick,locked,a,b,cargo]};
        var next=LocalInventorySortRules.Plan(account,before,new(2,0));
        Check.Equal(1L,next.Revision);Check.Equal(before.Gold,next.Gold);
        foreach(var row in LocalItemRules.All(before))
        {
            ushort expected=row.InstanceId==a.InstanceId?(ushort)65:row.InstanceId==b.InstanceId?(ushort)67:row.Slot;
            Check.True(LocalItemRules.Same(row with {Slot=expected},LocalItemRules.All(next).Single(x=>x.InstanceId==row.InstanceId)));
        }
        var nextAccount=LocalAssetsRules.ProposedGameplayAccount(account,before,account.Selected!,next);
        Check.True(ReferenceEquals(next,LocalInventorySortRules.Plan(nextAccount,next,new(2,0))));
        foreach(var command in new[]{new LocalInventorySortCommand(99,0),new(2,1),new(2,uint.MaxValue)})
            Check.Throws<InvalidDataException>(()=>LocalInventorySortRules.Plan(account,before,command));
        Check.Equal((ushort)78,before.Items.Single(x=>x.InstanceId==a.InstanceId).Slot);
        // Sparse weapons use their original full UID/core/attributes, with no template recreation.
        var equipment=LocalInventorySortRules.Plan(account,before,new(1,0));
        Check.Equal((ushort)9,equipment.Weapons.Single().Slot);
        Check.Equal(weapon.Weapon,equipment.Weapons.Single().Weapon);
        Check.Bytes(weapon.Raw119.ToArray(),equipment.Weapons.Single().Raw119.ToArray());
        var empty=before with {Weapons=[],Items=[]};
        Check.True(ReferenceEquals(empty,LocalInventorySortRules.Plan(account,empty,new(1,0))));
        var cargoLock=Stack(1,4,true) with {Location=2};var otherCargo=Stack(34,9) with {Location=2};
        var sharedCargo=Stack(4,5) with {Location=12};
        var personal=before with {Weapons=[weapon with {Location=2,Slot=100}],Items=[quick,locked,cargo,cargoLock,otherCargo,b,sharedCargo],AccountCargoCapacity=8};
        var sorted=LocalInventorySortRules.Plan(account,personal,new(20,0){List=2});
        foreach(var row in LocalItemRules.All(personal))
        {
            ushort destination=row.InstanceId==cargo.InstanceId?(ushort)0:row.InstanceId==otherCargo.InstanceId?(ushort)2:
                row.InstanceId==weapon.Weapon.InstanceId?(ushort)3:row.Slot;
            Check.True(LocalItemRules.Same(row with {Slot=destination},LocalItemRules.All(sorted).Single(x=>x.InstanceId==row.InstanceId)));
        }
        Check.Equal(personal.AccountRevision,sorted.AccountRevision);Check.Equal(personal.Gold,sorted.Gold);Check.Equal(personal.Cera,sorted.Cera);
        var sortedAccount=LocalAssetsRules.ProposedGameplayAccount(account,personal,account.Selected!,sorted);
        Check.True(ReferenceEquals(sorted,LocalInventorySortRules.Plan(sortedAccount,sorted,new(20,0){List=2})));
        foreach(var request in new[]{new LocalInventorySortCommand(1,0){List=2},new(20,1){List=2},new(21,0){List=12}})
            Check.Throws<InvalidDataException>(()=>LocalInventorySortRules.Plan(account,personal,request));
        // 账号金库 list=12 可整理：稀疏槽压紧；成品服差分显示锁定物品也一起压紧、锁标记保留。
        var vaultA=Stack(4) with {Location=12};var vaultB=Stack(6,3,true) with {Location=12};
        var vault=before with {Weapons=[],Items=[vaultA,vaultB],AccountCargoCapacity=8};
        var vaultSorted=LocalInventorySortRules.Plan(account,vault,new(20,0){List=12});
        Check.Equal((ushort)0,vaultSorted.Items.Single(x=>x.InstanceId==vaultA.InstanceId).Slot);
        var vaultLocked=vaultSorted.Items.Single(x=>x.InstanceId==vaultB.InstanceId);
        Check.Equal((ushort)1,vaultLocked.Slot);Check.True(vaultLocked.Attributes.Locked);
        Check.Throws<InvalidDataException>(()=>LocalInventorySortRules.Plan(account,vault with {AccountCargoCapacity=0},new(20,0){List=12}));
        Check.True(ReferenceEquals(empty,LocalInventorySortRules.Plan(account,empty,new(20,0){List=2})));
        Check.Throws<InvalidDataException>(()=>LocalInventorySortRules.Plan(account,empty with {PersonalCargoCapacity=0},new(20,0){List=2}));
        return Task.CompletedTask;
    }
}
