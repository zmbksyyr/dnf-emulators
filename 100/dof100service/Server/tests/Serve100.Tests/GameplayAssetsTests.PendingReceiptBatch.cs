using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static async Task PendingReceiptBatch()
    {
        var (store,path,account)=await New("pending-receipt-batch");
        var empty=await store.ReadAssetsAsync(account,default);
        var seed=LocalAssetsRules.PlanChange(account,empty,[],[],new(1),new("history","old","kept"));
        var (owner,before)=await Write(store,account,empty,seed);
        var reward=new LocalRewardReceipt("reward:batch","source","granted");
        var marker=new LocalRewardReceipt("dungeon-first-hunt:v1:1:12:0","reference","observed");
        var planned=LocalAssetsRules.PlanChange(owner,before,[],[new(Stack,2,new(0,0))],new(3),reward);
        planned=LocalAssetsRules.PlanChange(owner,planned,[],[],new(),marker);
        var keys=LocalAssetsRules.ValidateGameplayPlan(owner,before,owner.Selected!,planned);
        Check.True(keys.Length==2&&keys.Contains(reward.Key)&&keys.Contains(marker.Key));
        Check.True(ReferenceEquals(planned,LocalAssetsRules.PlanChange(owner,planned,[],[],new(5),marker)));

        // A copied plan with another dictionary cannot reuse the old append proof.
        void Reject(LocalAssetsSnapshot candidate)=>Check.Throws<InvalidDataException>(()=>
            LocalAssetsRules.ValidateGameplayPlan(owner,before,owner.Selected!,candidate));
        Reject(planned with {Receipts=planned.Receipts.Remove("history")});
        Reject(planned with {Receipts=planned.Receipts.SetItem("history",before.Receipts["history"] with {Result="lost"})});
        foreach(string prefix in new[]{"equipment-repair:","equipment-craft:"})
        {
            var audit=new LocalRewardReceipt(prefix+"unqualified","{}","{}");
            Reject(LocalAssetsRules.PlanChange(owner,planned,[],[],new(),audit));
            Reject(planned with {Receipts=planned.Receipts.Add(audit.Key,audit)});
        }
        var mileage=LocalAssetsRules.PlanChange(owner,planned,[],[],new(),new("mileage:unqualified","{}","{}"));
        Check.True(LocalMileageRules.Purchased(before,mileage)&&!LocalMileageRules.Purchased(before,planned));
        Reject(mileage with {Mileage=1});

        var (saved,assets)=await Write(store,owner,before,planned);
        Check.Equal(4L,assets.Gold);
        Check.Equal(3,assets.Receipts.Count);
        Check.Equal(before.Revision,assets.Receipts["history"].Revision);
        Check.Equal(assets.Revision,assets.Receipts[reward.Key].Revision);
        Check.Equal(assets.Revision,assets.Receipts[marker.Key].Revision);
        Check.Equal(assets.Items.Single().InstanceId,assets.Receipts[reward.Key].Grants.Single().InstanceId);
        Check.True(assets.Receipts[marker.Key].Grants.IsEmpty);
        var next=LocalAssetsRules.PlanChange(saved,assets,[],[],new(),new("next","separate","ok"));
        Check.Equal("next",LocalAssetsRules.ValidateGameplayPlan(saved,assets,saved.Selected!,next).Single());
        var cold=await new SqliteStateStore(path).ReadAssetsAsync(saved,default);
        Check.True(LocalItemRules.SameAssets(assets,cold));
    }
}
