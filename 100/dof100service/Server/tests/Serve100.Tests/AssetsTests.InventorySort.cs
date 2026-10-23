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
        return Task.CompletedTask;
    }
}
