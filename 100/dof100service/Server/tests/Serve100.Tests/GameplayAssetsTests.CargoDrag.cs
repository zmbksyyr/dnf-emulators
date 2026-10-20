using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static async Task CargoDragRules()
    {
        await CargoQuickSlotRules();
        var (_,_,account)=await New("cargo-drag-rules");
        var template=Stack with {FirstBagSlot=65,LastBagSlot=120,StackLimit=10};
        LocalItemAsset Item(byte list,ushort slot,uint count)=>new(Guid.NewGuid(),template,count,list,slot,new(0,0),new byte[119].ToImmutableArray(),[]);
        foreach(var (from,to) in new (byte,byte)[]{(0,2),(2,0),(0,12),(12,0),(2,12),(12,2)})
        {
            ushort first=to==0?(ushort)65:(ushort)2,empty=to==0?(ushort)66:(ushort)3,other=to==0?(ushort)67:(ushort)4;
            var source=Item(from,from==0?(ushort)68:(ushort)0,8);
            var existing=Item(to,first,8);var second=Item(to,other,9);
            var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[])
                {Items=[source,existing,second],PersonalCargoCapacity=8,AccountCargoCapacity=8};
            var request=Move(source,to,empty,8);
            var plan=LocalAssetsRules.Plan(account,before,request);
            Assert(plan.Result.DestinationSlot==first&&plan.Result.Count==2,"ACK must name actual first merged slot and delta");
            Assert(plan.Next.Items.Single(x=>x.InstanceId==existing.InstanceId).Count==10&&plan.Next.Items.Single(x=>x.InstanceId==second.InstanceId).Count==10,"Cross drag failed to fill existing stacks first");
            var spill=plan.Next.Items.Single(x=>x.Slot==empty&&x.Location==to);
            Assert(spill.Count==5&&spill.InstanceId==source.InstanceId,"Full source transfer did not retain UID for remainder");
            Assert(LocalItemRules.SameQuantities(before,plan.Next),"Cross drag lost or duplicated frozen inventory");
            var small=before with {Items=[source with {Count=1},existing]};
            var simple=LocalAssetsRules.Plan(account,small,request with {Count=1});
            Assert(simple.Next.Items.Length==1&&simple.Next.Items[0].InstanceId==existing.InstanceId&&simple.Next.Items[0].Count==9,"Explicit empty drag created a duplicate stack");
            var bound=before with {Items=[source,existing with {Attributes=existing.Attributes with {Binding=1}}]};
            var separated=LocalAssetsRules.Plan(account,bound,request);
            Assert(separated.Next.Items.Single(x=>x.InstanceId==existing.InstanceId).Count==8&&separated.Next.Items.Single(x=>x.Slot==empty&&x.Location==to).Count==8,"Different binding was merged");
            var opaque=before with {Items=[source,existing with {Raw119=existing.Raw119.SetItem(50,1)}]};
            Assert(LocalAssetsRules.Plan(account,opaque,request).Next.Items.Length==2,"Different opaque core was merged");
            var timed=before with {Items=[source,existing with {Attributes=existing.Attributes with {ExpiresAt=DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds()}}]};
            Assert(LocalAssetsRules.Plan(account,timed,request).Next.Items.Length==2,"Different expiry was merged");
        }
        foreach(byte list in new byte[]{0,2,12})
        {
            ushort sourceSlot=list==0?(ushort)65:(ushort)2,empty=list==0?(ushort)66:(ushort)3;
            var source=Item(list,sourceSlot,8);
            var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[])
                {Items=[source],PersonalCargoCapacity=8,AccountCargoCapacity=8};
            var split=LocalAssetsRules.Plan(account,before,Move(source,list,empty,3));
            Assert(split.Next.Items.Length==2&&split.Next.Items.Single(x=>x.InstanceId==source.InstanceId).Count==5,"Same-container explicit split was collapsed");
        }
        // Full vault still accepts a transfer spread over two compatible stacks;
        // one extra item must fail atomically without publishing the partial fills.
        var fullSource=Item(0,65,4);var a=Item(12,0,8);var b=Item(12,1,8);
        var full=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[])
            {Items=[fullSource,a,b],AccountCargoCapacity=2};
        var filled=LocalAssetsRules.Plan(account,full,Move(fullSource,12,ushort.MaxValue,4));
        Assert(filled.Next.Items.Length==2&&filled.Next.Items.All(x=>x.Count==10),"Full vault ignored aggregate compatible capacity");
        var overflow=full with {Items=[fullSource with {Count=5},a,b]};
        await Throws<InvalidDataException>(()=>Task.Run(()=>LocalAssetsRules.Plan(account,overflow,Move(overflow.Items[0],12,ushort.MaxValue,5))));
        Assert(overflow.Items[1].Count==8&&overflow.Items[2].Count==8,"Rejected overflow changed original snapshot");
    }

    private static async Task CargoDragPersistence()
    {
        var (store,path,account)=await New("cargo-drag-persistence");var before=await store.ReadAssetsAsync(account,default);
        var seed=await Write(store,account,before,LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Stack,18,new(0,0))));
        account=seed.Account;before=seed.Assets;var source=before.Items.Single();
        using(var first=await store.PrepareAssetsAsync(account,before,LocalAssetsRules.Plan(account,before,Move(source,2,2,5)).Next,default))
        {first.Commit();account=first.ProposedAccount;before=first.ProposedAssets;}
        source=before.Items.Single(x=>x.Location==0);var cargo=before.Items.Single(x=>x.Location==2);
        var plan=LocalAssetsRules.Plan(account,before,Move(source,2,3,7));
        Assert(plan.Result.DestinationSlot==2&&plan.Next.Items.Single(x=>x.Location==2).Count==12,"Third/fourth grid regression not fixed");
        using(var db=Open(path))using(var cmd=db.CreateCommand())
        {cmd.CommandText="CREATE TRIGGER reject_drag BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'drag fault'); END";cmd.ExecuteNonQuery();}
        await Throws<LocalEntryPersistenceException>(async()=>{using var write=await store.PrepareAssetsAsync(account,before,plan.Next,default);write.Commit();});
        Assert(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)),"Save failure changed a merged stack");
        using(var db=Open(path))using(var cmd=db.CreateCommand()){cmd.CommandText="DROP TRIGGER reject_drag";cmd.ExecuteNonQuery();}
        using(var write=await store.PrepareAssetsAsync(account,before,plan.Next,default))
        {write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;}
        Assert(before.Items.Single(x=>x.Location==0).InstanceId==source.InstanceId&&before.Items.Single(x=>x.Location==0).Count==6
            &&before.Items.Single(x=>x.Location==2).InstanceId==cargo.InstanceId,"Partial transfer changed existing UID");
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default)){select.Commit();account=select.Proposed;}
        Assert(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)),"Explicit empty drag did not restore exact quantities after relog");
    }
}
