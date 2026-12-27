using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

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
        var changed=LocalInventoryExpiryRules.Plan(saved.Account,before,mismatched,now);
        Assert(LocalItemRules.SameAssets(next,changed),"A changed daily item template blocked the saved bag deadline");
    }

    private static async Task ArchivedSelector()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        const uint id=490023510;
        LocalItemTemplate product;LocalGiftBoxDefinition gift;
        bool strict=ResourcePins.Strict;
        try
        {
            ResourcePins.Strict=config.Settings.GetValue("Resources:StrictContentPins",true);
            var fate=new LocalFateCatalog(pvf);Check.Equal(1,fate.Prepare());
            var exchange=new LocalFateExchangeCatalog(pvf,fate.Definition);Check.Equal(1,exchange.Prepare());
            product=exchange.Definition!.Offers[id].Product;
            var gifts=new LocalPvfGiftBoxCatalog(pvf);gifts.Prepare([id]);
            gift=gifts.Get(id)!;
        }
        finally{ResourcePins.Strict=strict;}
        var (store,_,account)=await New("archived-selector");
        var empty=await store.ReadAssetsAsync(account,default);
        var issued=LocalAssetsRules.PlanGrant(account,empty,new LocalAssetGrant(product,1,new(0,0)));
        var saved=await Write(store,account,empty,issued);
        var item=saved.Assets.Items.Single();
        var now=DateTimeOffset.UtcNow;
        Check.True(item.Attributes.ExpiresAt is null && gift.Template.ResourceExpiration==int.MaxValue);
        Check.True(ReferenceEquals(saved.Assets,LocalInventoryExpiryRules.Plan(saved.Account,saved.Assets,null,now)));
        foreach(uint reward in new uint[]{490023511,490023512,490023513})
        {
            var opened=LocalGiftBoxRules.Open(saved.Account,saved.Assets,item.Slot,[new(reward,0)],gift,now);
            var granted=opened.Items.Single();
            Check.Equal(reward,granted.Template.TemplateId);Check.Equal(5U,granted.Count);
            Check.True(!LocalInventoryExpiryRules.HasExpiredBag(opened,now));
        }
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(saved.Account,saved.Assets,item.Slot,[new(490023511,0)],
            gift with {Template=gift.Template with {ResourceHash=new string('D',64)}},now));
    }
    private static async Task BagExpiry()
    {
        var (store,path,account)=await New("bag-expiry");
        var empty=await store.ReadAssetsAsync(account,default);
        var acquired=DateTimeOffset.UtcNow;
        var deadline=acquired.AddHours(1);
        var stack=Stack with {FirstBagSlot=65,LastBagSlot=120,PvfGiftItem=true,RelativeLifetimeSeconds=3600};
        var weapon=Weapon with {PvfGiftItem=true,RelativeLifetimeSeconds=3600};
        var gear=weapon with {TemplateId=121,Kind=LocalItemKind.Equipment,WornSlot=19,WornSlotIsNative=true};
        var planned=LocalAssetsRules.PlanGrant(account,empty,
            LocalGiftBoxRules.Grant(stack,17,acquired),
            LocalGiftBoxRules.Grant(weapon,1,acquired,71),
            LocalGiftBoxRules.Grant(gear,1,acquired,72),
            LocalGiftBoxRules.Grant(gear,1,acquired.AddSeconds(1),73),
            LocalGiftBoxRules.Grant(Weapon with {TemplateId=122},1,acquired,74));
        var saved=await Write(store,account,empty,planned);account=saved.Account;
        // The normal grant path creates unlocked items. Reproduce persisted locks before a fresh read.
        using(var db=Open(path))using(var cmd=db.CreateCommand())
        {
            cmd.CommandText="""
                UPDATE local_item_assets SET attributes_json=json_set(attributes_json,'$.Locked',json('true'))
                  WHERE json_extract(template_json,'$.TemplateId')=121;
                UPDATE local_weapon_assets SET attributes_json=json_set(attributes_json,'$.Locked',json('true'));
                """;
            cmd.ExecuteNonQuery();
        }
        var before=await store.ReadAssetsAsync(account,default);
        var rows=LocalItemRules.All(before);
        Assert(rows.Length==5&&rows.Count(row=>row.Attributes.Locked)==4,"Missing protected expiry fixture");
        Assert(!LocalInventoryExpiryRules.HasExpiredBag(before,deadline.AddSeconds(-1))
            &&LocalInventoryExpiryRules.HasExpiredBag(before,deadline),"Expiry boundary must include the saved second");
        Assert(LocalInventoryExpiryRules.HasExpiredBag(before with {Items=[]},deadline),
            "An expired weapon alone must trigger the live bag sweep");
        var sorted=LocalItemRules.WithItems(before,rows.Select(row=>row with
            {Attributes=row.Attributes with {NativeSortLocked=true}}));
        var catalog=new ExpiryTemplates(stack with {ResourceHash=new string('C',64)});
        var next=LocalInventoryExpiryRules.Plan(account,before,catalog,deadline);
        var live=LocalInventoryExpiryRules.Plan(account,sorted,null,deadline);
        var retained=rows.Where(row=>row.Attributes.ExpiresAt is null||row.Attributes.ExpiresAt>deadline.ToUnixTimeSeconds()).ToArray();
        Assert(retained.Length==2&&LocalItemRules.All(next).Length==2&&LocalItemRules.All(live).Length==2,
            "Expected an unexpired equipment instance and a permanent weapon");
        foreach(var row in retained)
        {
            Assert(LocalItemRules.All(next).Any(item=>LocalItemRules.Same(item,row)),"Unexpired or permanent item changed");
            Assert(LocalItemRules.All(live).Any(item=>item.InstanceId==row.InstanceId&&item.Attributes.NativeSortLocked),
                "Live expiry dropped a surviving item's sort lock");
        }
        Assert(next.Receipts.Count==3&&live.Receipts.Count==3,"Expected one receipt per expired instance");
        foreach(var row in rows.Where(row=>row.Attributes.ExpiresAt==deadline.ToUnixTimeSeconds()))
        {
            string key="inventory:daily-expiry:"+row.InstanceId.ToString("N");
            using var audit=JsonDocument.Parse(live.Receipts[key].Result);
            Assert(audit.RootElement.GetProperty("NativeSortLocked").GetBoolean(),"Sort lock missing from retirement receipt");
            using var result=JsonDocument.Parse(next.Receipts[key].Result);
            Assert(result.RootElement.GetProperty("Removed").GetUInt32()==row.Count,"Expiry receipt lost the removed quantity");
        }
        using(var abandoned=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default)){}
        Assert(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)),"Rollback changed bag contents or receipts");
        var committed=await Write(store,account,before,next);
        var reopened=new SqliteStateStore(path);await reopened.InitializeLocalEntryAsync(default);
        var restored=await reopened.ReadAssetsAsync(committed.Account,default);
        Assert(LocalItemRules.SameAssets(committed.Assets,restored),"Expiry did not persist across restart");
        Assert(!LocalInventoryExpiryRules.HasExpiredBag(restored,deadline)
            &&ReferenceEquals(restored,LocalInventoryExpiryRules.Plan(committed.Account,restored,null,deadline)),
            "Repeated expiry should leave inventory and receipts unchanged");
    }
}
