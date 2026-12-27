using System.Collections.Immutable;
using Microsoft.Extensions.Configuration;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class InventoryDiscardTests
{
    internal sealed class Items : ILocalItemTemplates,ILocalInventoryDiscardCatalog
    {
        public LocalItemTemplate? Get(uint id)=>new CommerceIntegrationTests.Items().Get(id);
        public LocalInventoryDiscardDefinition? GetDiscard(uint id)=>Get(id) is {} item?new(id,item.ResourceHash):null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Inventory discard independent native18 protobuf request and deletion callback",Wire);
        yield return("Inventory discard preserves explicit restrictions and admits known account-bound lifetimes",ResourceRules);
        yield return("Inventory discard exact UID partial stack batch rollback and reconnect",Storage);
        yield return("Inventory discard bound timed gift partial stack persists and zero sale works above gold limit",GiftStorage);
        yield return("Inventory discard mixed sale credits only priced items and persists unpriced weapon deletion",MixedSale);
        yield return("Inventory discard real TCP18 Fate wrapper replay rejection SQL rollback and reconnect",CommerceIntegrationTests.InventoryDiscardTcp);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Inventory discard actual cold consumables separate trade restrictions from protected deletion",ColdConsumables);
        yield return("Inventory discard actual diamond amplification coupon and quest experience potion",ActualConsumables);
        yield return("Inventory discard actual PVF gift-registered weapon binder coupons and zero sale values",Actual);
    }
    private static Task ColdConsumables()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var cold=new LocalPvfItemTemplates(provider);
        var index=provider.ReadCommerceIndex("stackable").Entries;
        LocalItemTemplate Acquire(uint id)
        {
            string path=index[id];
            return LocalPvfItemTemplates.ParseGm(id,false,provider.ReadCommerceText(path),provider.Probe(path).Sha256)!;
        }
        var buyer=TownRouteCatalogTests.Character(100);
        var account=new LocalAccountSnapshot("discard",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[buyer],buyer);
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,1,buyer.Id,0,[]);
        // Skills, tickets, choice/random boxes, single-trade boxes, point gift,
        // returning player reward and timed consumables with no prepared parent.
        foreach(uint id in new uint[]{9,1031,7273,8236,10159809,10160379,10164634,10164636,490003263,
            490017645,490708599,490017646,6500,619,10147656,490709102,490705195})
        {
            var template=Acquire(id);
            if(id==10147656)
            {
                // Ordinary preparation has no daily reset, the granted copy does.
                cold.Prepare([id]);
                Check.True(cold.Get(id) is {DailyDeletion:false} && template.DailyDeletion);
            }
            var original=cold.Get(id);
            var seeded=LocalAssetsRules.PlanGrant(account,empty,LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UtcNow));
            var row=seeded.Items.Single() with {InstanceId=Guid.NewGuid()};
            seeded=seeded with {Items=[row]};
            var request=new LocalInventoryDiscardCommand(1,0,0,0,[new(1,row.Slot,id,1)]);
            Check.True(cold.ResolveDiscard(template).Permission!=null,$"Expected cold discard permission for {id}");
            Check.True(LocalInventoryDiscardRules.Plan(account,seeded,request,cold).Items.IsEmpty);
            Check.True(ReferenceEquals(original,cold.Get(id)),"Discard changed the acquisition template");
            Check.True(cold.ResolveDiscard(template with {ResourceHash=new('0',64)}).Permission is null);
            Check.True(cold.ResolveDiscard(template with {StackLimit=template.StackLimit==1?2u:1u}).Permission is null);
            var expired=seeded with {Items=[row with {Attributes=row.Attributes with {ExpiresAt=1}}]};
            Check.Throws<InvalidDataException>(()=>LocalInventoryDiscardRules.Plan(account,expired,request,cold));
        }
        // LocalItemTemplate normalizes historical PVF dates to the native maximum.
        // C18 still checks the actual instance deadline, not the original event date.
        var device=Acquire(490709102);
        Check.Equal((long?)int.MaxValue,device.ResourceExpiration);
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Grant(device,1,DateTimeOffset.FromUnixTimeSeconds(int.MaxValue)));
        Check.True(cold.ResolveDiscard(Acquire(2681543)).Permission is null); // [trade delete]
        return Task.CompletedTask;
    }
    private static Task ActualConsumables()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var items=new LocalPvfItemTemplates(provider);
        var buyer=TownRouteCatalogTests.Character(100);
        var account=new LocalAccountSnapshot("discard",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[buyer],buyer);
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,1,buyer.Id,0,[]);
        foreach(uint id in new uint[]{9,490708599,490017646})
        {
            items.PrepareGm(id);var template=items.GetGm(id)!;
            var text=provider.ReadCommerceText(provider.ReadCommerceIndex("stackable").Entries[id]);
            Check.True(LocalPvfInventoryDiscard.Parse(template,text+"\n[cant delete]\n1") is null);
            if(id==490708599)Check.True(template.AccountAfterFirstTrade);
            if(id==9)Check.True(text.Contains("`[etc]` 0")&&text.Contains("`[trade]`"));
            var seeded=LocalAssetsRules.PlanGrant(account,empty,LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UtcNow));
            seeded=seeded with {Items=[seeded.Items.Single() with {InstanceId=Guid.NewGuid()}]};
            var row=seeded.Items.Single();
            var request=new LocalInventoryDiscardCommand(1,0,0,0,[new(1,row.Slot,id,1)]);
            var next=LocalInventoryDiscardRules.Plan(account,seeded,request,items);
            Check.True(next.Items.IsEmpty);
            Check.Throws<InvalidDataException>(()=>LocalInventoryDiscardRules.Plan(account,next,request,items));
        }
        return Task.CompletedTask;
    }
    private static Task Wire()
    {
        byte[] body=Convert.FromHexString("1200000010001A0C0801102B18CFD5E9BE012001200000");
        var request=LocalInventoryDiscardPackets.Read(body);Check.Equal(0u,request.List);Check.Equal(0u,request.Context);Check.Equal((byte)0,request.State);
        Check.Equal(new LocalDiscardRow(1,43,400190159,1),request.Rows.Single());
        Check.Bytes(Convert.FromHexString("010C00000008001206082B100118011800"),LocalInventoryDiscardPackets.Accepted(request.Rows));
        Check.Bytes(Convert.FromHexString("0000000400000008001800"),LocalInventoryDiscardPackets.Rejected());
        for(int i=0;i<body.Length;i++){byte[] shortBody=body[..i];Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.Read(shortBody));}
        foreach(string hex in new[]{"040000001000200000","1000000010001A0A0801102B18CFD5E9BE01200000",
            "1000000010001A0A0801102B180120012001200000","130000001080001A0C0801102B18CFD5E9BE012001200000",
            "1200000010001A0C0801102B18FFD5E9BE112001200000"})
            Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.Read(Convert.FromHexString(hex)));
        foreach(string protobuf in new[]{"100010001A0C0801102B18CFD5E9BE0120012000",
            "10001A0E08010801102B18CFD5E9BE0120012000","100028001A0C0801102B18CFD5E9BE0120012000",
            "10001A0E0801102B18CFD5E9BE01200128002000","1080"})
        {
            byte[] bytes=Convert.FromHexString(protobuf),frame=new byte[bytes.Length+5];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(frame,(uint)bytes.Length);bytes.CopyTo(frame,4);
            Check.Throws<ProtocolException>(()=>LocalInventoryDiscardPackets.Read(frame));
        }
        return Task.CompletedTask;
    }
    private static Task ResourceRules()
    {
        var template=new Items().Get(20)!;const string plain="[attach type]\n`[free]`\n";
        Check.Equal(new LocalInventoryDiscardDefinition(20,template.ResourceHash),LocalPvfInventoryDiscard.Parse(template,plain)!);
        Check.Equal(new LocalInventoryDiscardDefinition(20,template.ResourceHash),LocalPvfInventoryDiscard.Parse(template,plain+plain)!);
        Check.True(LocalPvfInventoryDiscard.Parse(template,plain.Replace("[free]","[trade]")+plain.Replace("[free]","[trade]")) is not null);
        Check.Throws<InvalidDataException>(()=>LocalPvfInventoryDiscard.Parse(template,plain+plain.Replace("[free]","[account]")));
        foreach(string restriction in new[]{"[cant delete]\n1","[drop permission]\n0","[quest]\n1","[lock]\n1","[usable period]\n1"})
            Check.True(LocalPvfInventoryDiscard.Parse(template,plain+restriction) is null);
        Check.True(LocalPvfInventoryDiscard.Parse(template,"[attach type]\n`[sealing]`\n") is not null);
        const string ticket="[attach type]\n`[trade]`\n[stackable type]\n`[etc]` 1\n";
        var consumable=new Items().Get(10)!;
        Check.True(LocalPvfInventoryDiscard.Parse(consumable,ticket)!=null);
        foreach(string restriction in new[]{"[cant delete]\n1","[drop permission]\n0","[lock]\n1","[quest]\n1","[daily delete item]\n1"})
            Check.True(LocalPvfInventoryDiscard.Parse(consumable,ticket+restriction) is null);
        Check.True(LocalPvfInventoryDiscard.Parse(consumable,ticket+"[trade limit max]\n1") is not null);
        Check.True(LocalPvfInventoryDiscard.Parse(consumable with {FirstBagSlot=121,LastBagSlot=176},ticket.Replace("[etc]","[material]")) is not null);
        Check.True(LocalPvfInventoryDiscard.Parse(consumable,ticket.Replace("[trade]","[trade delete]")) is null);
        Check.True(LocalPvfInventoryDiscard.Parse(consumable,ticket.Replace("[trade]","[trade limit]")) is not null);
        Check.True(LocalPvfInventoryDiscard.Parse(template with {PvfGiftItem=true},plain) is not null);
        Check.True(LocalPvfInventoryDiscard.Parse(template with {RelativeLifetimeSeconds=60},plain+"[usable period]\n1") is not null);
        Check.True(LocalPvfInventoryDiscard.Parse(template with {ResourceExpiration=1922997600},"[attach type]\n`[account]`\n[expiration date]\n`2030-12-09 06:00:00`") is not null);
        Check.True(LocalPvfInventoryDiscard.Parse(new Items().Get(10)! with {FirstBagSlot=177,LastBagSlot=232},plain) is null);
        return Task.CompletedTask;
    }
    private sealed class GiftItems(LocalItemTemplate template) : ILocalItemTemplates,ILocalInventoryDiscardCatalog
    {
        public LocalItemTemplate? Get(uint id)=>id==template.TemplateId?template:null;
        public LocalInventoryDiscardDefinition? GetDiscard(uint id)=>Get(id) is {} t?new(t.TemplateId,t.ResourceHash):null;
    }
    private static async Task GiftStorage()
    {
        var f=await QuestCinematicTests.Fixture.Create("gift-disposal");await f.Position(38,0,100,100);
        var template=new Items().Get(10)! with {PvfGiftItem=true,ResourceExpiration=1922997600};
        var items=new GiftItems(template);
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(template,5,DateTimeOffset.UtcNow)],new(Gold:500));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var source=LocalItemRules.All(f.Assets).Single();
        var catalog=CommerceTests.FixtureCatalog(change:(texts,_)=>texts["stackable/local.stk"]=texts["stackable/local.stk"].Replace("[value]\n10\n","").Replace("[price]\n5\n",""));
        catalog.PreheatItem(10);
        var executor=new LocalCommerceExecutor(f.Store,catalog,items,new FoundationExecutor());
        var effect=await executor.ExecuteAsync(new LocalInventoryDiscardCommand(1,0,0,0,[new(1,source.Slot,10,2)]),f.Context(),default);
        using(var prepared=effect.Prepared)
        {Check.True(prepared is not null);Check.True(prepared!.Commit() is null);var result=(LocalCommerceOutcome)prepared.Success.Outcome!;f.Account=result.Account;f.Assets=result.Assets!;}
        var remaining=LocalItemRules.All(f.Assets).Single();Check.Equal(3u,remaining.Count);Check.Equal(source.InstanceId,remaining.InstanceId);
        Check.Equal(source.Attributes,remaining.Attributes);Check.Bytes(source.Raw119.ToArray(),remaining.Raw119.ToArray());
        // A zero-price sale is a debit, not a positive gold credit. It remains
        // possible even when the inherited balance is above the carry limit.
        var high=f.Assets with {CarryLimits=new(new ZeroGoldPolicy(),long.MaxValue)};
        var plan=LocalAssetMutations.PlanChange(f.Account,high,[new(remaining.InstanceId,1,remaining)],[],new(Gold:catalog.SalePrice(10)));
        Check.Equal(high.Gold,plan.Gold);
        var sold=await executor.ExecuteAsync(new LocalSellCommand(2,1,2,[new(0,remaining.Slot,1)]),f.Context(),default);
        using(var prepared=sold.Prepared)
        {Check.True(prepared is not null);Check.True(prepared!.Commit() is null);var result=(LocalCommerceOutcome)prepared.Success.Outcome!;Check.Equal(LocalCommerceStatus.Sold,result.Result);f.Account=result.Account;f.Assets=result.Assets!;}
        await f.Reconnect(Guid.NewGuid());Check.Equal(2u,LocalItemRules.All(f.Assets).Single().Count);Check.Equal(500L,f.Assets.Gold);
    }
    private sealed class ZeroGoldPolicy : ILocalAssetCarryPolicy
    {public long GoldCarryLimit(byte level)=>0;public long ItemWeight(uint id)=>0;}
    private static async Task MixedSale()
    {
        var f=await QuestCinematicTests.Fixture.Create("mixed-zero-sale");await f.Position(38,0,100,100);
        var items=new Items();
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[
            new(items.Get(10)!,5,new(0,0)),new(items.Get(20)!,1,new(123,10))],new(Gold:500));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var catalog=CommerceTests.FixtureCatalog(equipment:true,change:(texts,_)=>
            texts["equipment/local.equ"]=texts["equipment/local.equ"].Replace("[price]\n100\n[value]\n100\n",""));
        catalog.PreheatItem(20);
        var executor=new LocalCommerceExecutor(f.Store,catalog,items,new FoundationExecutor());
        var rows=LocalItemRules.All(f.Assets);
        var stack=rows.Single(r=>r.Template.TemplateId==10);var weapon=rows.Single(r=>r.Template.TemplateId==20);
        var sold=await executor.ExecuteAsync(new LocalSellCommand(1,1,2,[new(0,weapon.Slot,1),new(0,stack.Slot,2)]),f.Context(),default);
        using(var prepared=sold.Prepared)
        {Check.True(prepared is not null);Check.True(prepared!.Commit() is null);var result=(LocalCommerceOutcome)prepared.Success.Outcome!;Check.Equal(LocalCommerceStatus.Sold,result.Result);f.Account=result.Account;f.Assets=result.Assets!;}
        await f.Reconnect(Guid.NewGuid());
        var remaining=LocalItemRules.All(f.Assets).Single();
        Check.Equal(stack.InstanceId,remaining.InstanceId);Check.Equal(3u,remaining.Count);Check.Equal(504L,f.Assets.Gold);
    }
    private static async Task Storage()
    {
        var f=await QuestCinematicTests.Fixture.Create("inventory-discard");var items=new Items();
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[
            new(items.Get(10)!,5,new(0,0)),new(items.Get(20)!,1,new(123,10))],new(Gold:500));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var before=f.Assets;var stack=LocalItemRules.All(before).Single(r=>r.Template.TemplateId==10);var weapon=LocalItemRules.All(before).Single(r=>r.Template.TemplateId==20);
        LocalInventoryDiscardCommand Request(params LocalInventoryDiscardLine[] rows)=>new(1,0,0,0,rows.ToImmutableArray());
        var command=Request(new(1,stack.Slot,10,2),new(1,weapon.Slot,20,1));
        var plan=LocalInventoryDiscardRules.Plan(f.Account,before,command,items);var remaining=LocalItemRules.All(plan).Single();
        Check.Equal(stack.InstanceId,remaining.InstanceId);Check.Equal(3u,remaining.Count);Check.Equal(stack.Attributes,remaining.Attributes);
        Check.Bytes(stack.Raw119.ToArray(),remaining.Raw119.ToArray());Check.Equal(before.Gold,plan.Gold);Check.Equal(before.Cera,plan.Cera);
        foreach(var invalid in new[]{command with {List=3},command with {State=1},command with {Context=1},command with {Rows=default},
            Request(new LocalInventoryDiscardLine(2,stack.Slot,10,1)),Request(new LocalInventoryDiscardLine(1,stack.Slot,11,1)),Request(new LocalInventoryDiscardLine(1,stack.Slot,10,6)),
            Request(new(1,stack.Slot,10,1),new(1,stack.Slot,10,1)),Request(new(1,stack.Slot,10,2),new(1,64,20,1))})
            Check.Throws<InvalidDataException>(()=>LocalInventoryDiscardRules.Plan(f.Account,before,invalid,items));
        var locked=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(r=>r.InstanceId==weapon.InstanceId?r with {Attributes=r.Attributes with {Locked=true}}:r));
        Check.Throws<InvalidDataException>(()=>LocalInventoryDiscardRules.Plan(f.Account,locked,command,items));
        var moved=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(r=>r.InstanceId==weapon.InstanceId?r with {Location=3,Slot=12}:r));
        Check.Throws<InvalidDataException>(()=>LocalInventoryDiscardRules.Plan(f.Account,moved,command,items));
        var executor=new LocalCommerceExecutor(f.Store,CommerceTests.FixtureCatalog(),items,new FoundationExecutor());
        var badBatch=Request(command.Rows[0],new(1,64,20,1));
        var rejected=await executor.ExecuteAsync(badBatch,f.Context(),default);
        Check.True(rejected.Prepared is null && rejected.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected} outcome
            && outcome.FailedDiscard==badBatch.Rows[1] && outcome.Reason=="Inventory discard source is absent");
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        var abandoned=await executor.ExecuteAsync(command,f.Context(),default);using(abandoned.Prepared){}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        using(var db=CommerceOpen(f.File))
        {using var sql=db.CreateCommand();sql.CommandText="CREATE TRIGGER reject_discard BEFORE DELETE ON local_weapon_assets BEGIN SELECT RAISE(ABORT,'discard rollback'); END";sql.ExecuteNonQuery();}
        var failed=await executor.ExecuteAsync(command,f.Context(),default);Check.Equal(LocalCommerceStatus.PersistenceFailure,((LocalCommerceOutcome)failed.Outcome!).Result);
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        using(var db=CommerceOpen(f.File)){using var sql=db.CreateCommand();sql.CommandText="DROP TRIGGER reject_discard";sql.ExecuteNonQuery();}
        var effect=await executor.ExecuteAsync(command,f.Context(),default);using(var prepared=effect.Prepared)
        {
            Check.True(prepared is not null);Check.True(prepared!.Commit() is null);var result=(LocalCommerceOutcome)prepared.Success.Outcome!;
            Check.Equal(LocalCommerceStatus.InventoryDiscarded,result.Result);f.Account=result.Account;f.Assets=result.Assets!;
        }
        Check.Equal(before.Gold,f.Assets.Gold);Check.Equal(0,f.Assets.Receipts.Count-before.Receipts.Count);
        var old=f.Account;await f.Reconnect(Guid.NewGuid());Check.Equal(3u,LocalItemRules.All(f.Assets).Single().Count);Check.Equal(stack.InstanceId,LocalItemRules.All(f.Assets).Single().InstanceId);
        var stale=await executor.ExecuteAsync(command,f.Context(old),default);Check.Equal(LocalCommerceStatus.LeaseLost,((LocalCommerceOutcome)stale.Outcome!).Result);
    }
    private static Microsoft.Data.Sqlite.SqliteConnection CommerceOpen(string file)
    {var db=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{DataSource=file,ForeignKeys=true,Pooling=false}.ToString());db.Open();return db;}
    private static Task Actual()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var items=new LocalPvfItemTemplates(provider);items.Prepare([27601,400190159,1107,101040192]);
        foreach(uint id in new uint[]{27601,400190159,1107})
        {Check.True(items.Get(id) is not null);Check.True(items.GetDiscard(id) is {} allowed && allowed.Template==id && allowed.ResourceHash==items.Get(id)!.ResourceHash);}
        // Gift registration precedes the ordinary startup pass. Previously it
        // populated Get(), causing Prepare() to skip the deletion permission.
        var gifts=new LocalPvfItemTemplates(provider);
        gifts.RegisterGiftTemplates([items.Get(101040192)!]);
        var commerce=new LocalCommerceCatalog(provider);bool strict=ResourcePins.Strict;
        try{ResourcePins.Strict=effective.Settings.GetValue("Resources:StrictContentPins",true);commerce.Prepare();}
        finally{ResourcePins.Strict=strict;}
        commerce.PreheatItem(9);Check.Equal(0u,commerce.SalePrice(9));
        foreach(uint id in new uint[]{21,490709569,490709586,490706390,490709585})
        {
            string path=provider.ReadCommerceIndex("stackable").Entries[id];
            var template=LocalPvfGiftItemTemplates.Parse(id,false,provider.ReadCommerceText(path),provider.Probe(path).Sha256);
            gifts.RegisterGiftTemplates([template]);commerce.PreheatItem(id);
            Check.Equal(0u,commerce.SalePrice(id));Check.True(gifts.GetDiscard(id) is not null);
        }
        gifts.Prepare([101040192,21]);Check.True(gifts.GetDiscard(101040192) is not null);
        return Task.CompletedTask;
    }
}
