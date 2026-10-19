using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private sealed class ExpiryTemplates(LocalItemTemplate template) : ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id==template.TemplateId?template:null;}
    private static async Task DailyExpiry()
    {
        var (store,path,account)=await New("daily-expiry");var before=await store.ReadAssetsAsync(account,default);
        var now=DateTimeOffset.UtcNow;
        var template=new LocalItemTemplate(490709073,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,1,1,new string('B',64))
            {PvfGiftItem=true,DailyDeletion=true,WeaponQualification=LocalWeaponQualification.None};
        var expired=LocalGiftBoxRules.Grant(template,1,now.AddDays(-2));
        var valid=LocalGiftBoxRules.Grant(template,1,now);
        // Create legitimate instances at their acquisition times, then let the
        // injected clock cross the deadline. No online player database is used.
        var planned=LocalAssetsRules.PlanGrant(account,before,expired,valid);
        var saved=await Write(store,account,before,planned);account=saved.Account;before=saved.Assets;
        var catalog=new ExpiryTemplates(template);
        var next=LocalInventoryExpiryRules.Plan(account,before,catalog,now);
        Assert(next.Items.Length==1&&next.Items[0].Attributes.ExpiresAt>now.ToUnixTimeSeconds(),"Expiry removed a future instance or retained expired daily item");
        Assert(next.Receipts.Count==1&&next.Receipts.Single().Value.Input.Contains("Raw119"),"Retirement omitted full saved instance audit");
        using(var abandoned=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default)){}
        Assert(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)),"Abandoned retirement removed item");
        var committed=await Write(store,account,before,next);account=committed.Account;
        var restored=await store.ReadAssetsAsync(account,default);
        Assert(LocalItemRules.SameAssets(committed.Assets,restored),"Retirement or its audit did not persist");
        Assert(ReferenceEquals(restored,LocalInventoryExpiryRules.Plan(account,restored,catalog,now)),"Repeated retirement changed saved state");
        var mismatched=new ExpiryTemplates(template with {ResourceHash=new string('C',64)});
        Assert(ReferenceEquals(before,LocalInventoryExpiryRules.Plan(saved.Account,before,mismatched,now)),"Changed resource retired a legacy instance");
    }
}
