using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static async Task CheckCashBalances(Socket socket,ushort sequence,uint cera,uint previousMileage,uint mileage)
    {
        byte[] wallet=new byte[13];wallet[0]=1;
        BinaryPrimitives.WriteUInt32LittleEndian(wallet.AsSpan(1),cera);
        Check.Bytes(wallet,(await Expected(socket,0,53,sequence)).Body);
        if(previousMileage==mileage)return; // On replay the next frame must be the inventory.
        // N524 is 24 bytes. This server projects the current balance as cumulative
        // mileage and has no separate period ledger. Verify the entire zero tail.
        byte[] change=new byte[24];
        BinaryPrimitives.WriteUInt32LittleEndian(change.AsSpan(1),previousMileage);
        BinaryPrimitives.WriteUInt32LittleEndian(change.AsSpan(5),mileage);
        BinaryPrimitives.WriteUInt32LittleEndian(change.AsSpan(9),mileage);
        Check.Bytes(change,(await Expected(socket,0,524,sequence)).Body);
    }

    private static IEnumerable<(string,Func<Task>)> CashProductCases()
    {
        yield return("Cash products real TCP coin wallet pet egg identity atomic rejection replay and reconnect",CashProductsTcp);
        yield return("Cash products real SQLite mixed coin pet grant failure rolls back serial and wallets",CashProductsRollback);
        yield return("Cash package intact expiry account limit across characters rollback and restart",CashPackageStorage);
        yield return("Cash package real TCP intact inventory expiry and weekly851 snapshot reconnect",CashPackageTcp);
        yield return("Cash Linus mould TCP purchase rollback material slot and replay",CashMouldTcp);
        yield return("Cash weekly gift SQLite purchase lifetime rollback replay opening and restart",CashGiftStorage);
    }
    internal static IEnumerable<(string,Func<Task>)> FullCashProductCases()
    {
        yield return("Cash products actual PVF coin packs pet eggs and intact autumn packages",ActualCashProducts);
        yield return("Cash weekly gift actual PVF qualified105700 and unknown flag rejection",CashGiftCatalogTests.Actual);
    }
    private static Task ActualCashProducts()
    {
        using var configuration=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(configuration.PvfPath,configuration.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);var items=new LocalPvfItemTemplates(provider);
        bool strict=ResourcePins.Strict;
        try
        {
            ResourcePins.Strict=configuration.Settings.GetValue("Resources:StrictContentPins",true);
            catalog.Prepare();
            items.Prepare(catalog.TemplateIds.Add(490709749));
        }
        finally{ResourcePins.Strict=strict;}
        var character=new LocalCharacter(1,0,"RESOURCE",0,1,0,0,new Characters().Get(0)!.Stats,38,0,0,0,0,0,"");
        foreach(var (id,count,price) in new (uint,uint,uint)[]{(100000,10,880),(100001,30,2480),(100002,50,3880),(100003,100,7280),(100004,1,100)})
        {
            var offer=catalog.ResolveCash(character,id);Check.True(offer.RevivalCoins);Check.Equal(count,offer.Count);Check.Equal(price,offer.Cera);
            Check.True(!catalog.TemplateIds.Contains(1));
        }
        foreach(var (id,template,price) in new (uint,uint,uint)[]{(105016,63022,19800),(102542,100330837,21000)})
        {
            var offer=catalog.ResolveCash(character,id);Check.Equal(template,offer.TemplateId);Check.Equal(price,offer.Cera);
            Check.Equal(LocalSpecialItemKind.Pet,offer.PetTemplate!.Kind);Check.Equal((ushort)26,offer.PetTemplate.WornSlot);
        }
        // 本地 PVF 保留 490709749 的旧包定义和开包内容，未必仍在 [package] 中出售。
        var packages=CommerceResourceTexts.Block(provider.ReadCommerceText("etc/(r)cerashop.etc"),"package");
        if(System.Text.RegularExpressions.Regex.IsMatch(packages,@"\b106036\s+490709749\b"))
        {
            var autumn=catalog.ResolveCash(character,106036);Check.Equal(666u,autumn.Cera);Check.Equal(310u,autumn.AccountRestriction);Check.Equal(1u,autumn.AccountLimit);
        }
        else Check.Throws<InvalidDataException>(()=>catalog.ResolveCash(character,106036));
        var box=items.Get(490709749)!;Check.True(box.CashPackage);Check.Equal((long)int.MaxValue,box.ResourceExpiration!.Value);
        var package=catalog.ResolvePackage(490709749);Check.Equal(3,package.Contents.Length);
        Check.Equal(2u,package.Contents.Single(c=>c.Template.TemplateId==490709751).Count);
        Check.Equal((byte)100,items.Get(490709751)!.MinimumLevel);
        Check.Equal((long)int.MaxValue,items.Get(490709752)!.ResourceExpiration!.Value);
        foreach(var (id,count) in new (uint,uint)[]{(105872,1),(105873,10),(105874,50),(105875,100)})
        {
            var disguise=catalog.ResolveCash(character,id);Check.Equal(count,disguise.Count);Check.Equal(500*count,disguise.Cera);
            Check.Equal(2,disguise.BonusItems.Length);Check.True(disguise.BonusItems.All(b=>b.Count==count));
        }
        Check.Equal((ushort)65,items.Get(490708126)!.FirstBagSlot);Check.Equal((ushort)121,items.Get(490708134)!.FirstBagSlot);
        var mold=catalog.ResolveCash(character,105499);Check.Equal(490704427u,mold.TemplateId);Check.Equal(1u,mold.Count);Check.Equal(2590u,mold.Cera);
        Check.Equal((ushort)121,items.Get(mold.TemplateId)!.FirstBagSlot);Check.True(mold.BonusItems.IsEmpty);
        var large=catalog.ResolveCash(character,106034);Check.Equal(33800u,large.Cera);Check.Equal(490709585u,large.TemplateId);
        if(large.AutumnGifts is {} gifts)
            Check.True(gifts.Boxes.Append(gifts.Token).All(t=>t.MinimumLevel==1&&t.UsableJobs==ushort.MaxValue&&t.ResourceExpiration==int.MaxValue));
        Check.Equal((long)int.MaxValue,items.Get(large.TemplateId)!.ResourceExpiration!.Value);
        var saint=catalog.ResolvePackage(large.TemplateId);Check.Equal(10,saint.Contents.Length);
        Check.Equal(14u,saint.Contents.Aggregate(0u,(sum,row)=>sum+row.Count));
        foreach(var content in saint.Contents)
        {
            Check.Equal(items.Get(content.Template.TemplateId),content.Template);
            Check.True(content.Template.CashPackageReward);
            Check.Equal(content.Template.TemplateId==490709628?(ushort)121:(ushort)65,content.Template.FirstBagSlot);
            Check.Equal(content.Template.TemplateId==490709628?5u:1u,content.Count);
            Check.Equal((long)int.MaxValue,content.Template.ResourceExpiration!.Value);
        }
        foreach(uint discounted in new uint[]{108749,108750})
        {
            var discountedOffer=catalog.ResolveCash(character,discounted);
            Check.Equal(106034u,discountedOffer.OriginalCommodity);
            Check.True(!discountedOffer.RequiredCouponTemplates.IsEmpty);
            Check.Equal(large.TemplateId,discountedOffer.TemplateId);
        }
        return Task.CompletedTask;
    }
    private static async Task CashMouldTcp()
    {
        string folder=Path.Combine(Program.Work,"cash-mould-tcp");Directory.CreateDirectory(folder);string path=Path.Combine(folder,"commerce.db");
        await Seed(path);Sql(path,"UPDATE local_entry_accounts SET cera=6000,asset_revision=asset_revision+1");
        await using var fixture=await Fixture.Create(folder,commerce:CommerceTests.FixtureCatalog(cashServices:true));
        using var socket=await fixture.Open();await Enter(socket);string before=CashCartFacts(path);
        Sql(path,"CREATE TRIGGER reject_mould BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'mould rollback'); END");
        await Send(socket,64,CommerceTests.CashCartBody(105499),830);
        Check.Bytes(CashCartFailure(105499,20),(await Expected(socket,1,64,830)).Body);await CashCartBarrier(socket,831);Check.Equal(before,CashCartFacts(path));
        Sql(path,"DROP TRIGGER reject_mould");
        await Send(socket,64,CommerceTests.CashCartBody(105499),832);
        Check.Bytes(CashCartAck(105499,0,0),(await Expected(socket,1,64,832)).Body);
        await CheckCashBalances(socket,832,3410,0,25);
        var bag=(await Expected(socket,0,13,832)).Body;await CashCartBarrier(socket,833);
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var item=saved.Items.Single();
        Check.Equal(25L,saved.Mileage);Check.Equal(3410L,saved.Cera);
        Check.Equal(490704427u,item.Template.TemplateId);Check.Equal(1u,item.Count);Check.Equal((ushort)121,item.Slot);
        await Send(socket,64,CommerceTests.CashCartBody(105499),832);
        Check.Bytes(CashCartAck(105499,0,0),(await Expected(socket,1,64,832)).Body);
        await CheckCashBalances(socket,832,3410,25,25);Check.Bytes(bag,(await Expected(socket,0,13,832)).Body);
        await CashCartBarrier(socket,834);Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
    }
    private static async Task CashProductsTcp()
    {
        string folder=Path.Combine(Program.Work,"cash-products-tcp");Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"commerce.db");await Seed(path);
        Sql(path,"UPDATE local_entry_accounts SET cera=50000,asset_revision=asset_revision+1");
        var catalog=CommerceTests.FixtureCatalog(cashServices:true);
        Check.Equal(10u,catalog.ResolveCash(new LocalCharacter(1,0,"test",0,1,0,0,new Characters().Get(0)!.Stats,38,0,0,0,0,0,""),100000).Count);
        LocalSpecialAssetsState committed;
        await using(var fixture=await Fixture.Create(folder,commerce:catalog))
        {
            using var socket=await fixture.Open();await Enter(socket);
            foreach(uint previousMileage in new uint[]{0,206})
            {
                const ushort seq=710;
                await Send(socket,64,CommerceTests.CashCartBody(100000,105016),seq);
                Check.Bytes(CashCartAck(100000,0,1),(await Expected(socket,1,64,seq)).Body);
                Check.Bytes(CashCartAck(105016,1,1),(await Expected(socket,1,64,seq)).Body);
                await CheckCashBalances(socket,seq,29320,previousMileage,206);
                byte[] bag=(await Expected(socket,0,13,seq)).Body;
                // list0 + expansion + count; two 119-byte wallet rows, coin count at its core+6.
                Check.Equal(10u,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(5+119+6)));
                var petBag=(await Expected(socket,0,13,seq)).Body;
                Check.Equal((byte)7,petBag[0]);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(petBag.AsSpan(1)));
                Check.Equal(63022u,BinaryPrimitives.ReadUInt32LittleEndian(petBag.AsSpan(5)));
                await Expected(socket,0,105,seq);await CashCartBarrier(socket,711);
            }
            var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal(10L,saved.Coin);Check.Equal(29320L,saved.Cera);Check.Equal(206L,saved.Mileage);Check.Equal(0,LocalItemRules.All(saved).Length);
            committed=fixture.Account.Selected!.Gameplay.SpecialAssets;
            var pet=committed.Items.Single();Check.Equal(63022u,pet.Template.TemplateId);Check.Equal((ushort)0,pet.Slot);
            Check.True(pet.InstanceId!=Guid.Empty && pet.Pet!.DetailId!=Guid.Empty && pet.Pet.NativeSerial!=0);
            Check.Equal((byte)1,pet.Pet!.Level);Check.Equal((byte)100,pet.Pet.Satiety);
            string facts=CashCartFacts(path);
            await Send(socket,64,CommerceTests.CashCartBody(100001,999),712);
            Check.Bytes(CashCartFailure(100001,20),(await Expected(socket,1,64,712)).Body);
            await CashCartBarrier(socket,713);Check.Equal(facts,CashCartFacts(path));
        }
        await using var reopened=await Fixture.Create(folder,commerce:catalog);
        using var reconnect=await reopened.Open();await Enter(reconnect);
        Check.True(LocalSpecialAssetsRules.SameState(committed,reopened.Account.Selected!.Gameplay.SpecialAssets));
        var restored=await reopened.Store.ReadAssetsAsync(reopened.Account,default);
        Check.Equal(10L,restored.Coin);Check.Equal(206L,restored.Mileage);
    }
    private static async Task CashProductsRollback()
    {
        string path=Path.Combine(Program.Work,"cash-products-rollback.db");await Seed(path);
        Sql(path,"UPDATE local_entry_accounts SET cera=50000,asset_revision=asset_revision+1");
        var store=new SqliteStateStore(path);
        await using var owner=new GameSession(8,new LocalCommerceExecutor(store,CommerceTests.FixtureCatalog(cashServices:true),new Items(),new LocalEntryExecutor(store,new Characters())));
        await Enter(owner);var before=await store.ReadAssetsAsync(Account(owner),default);string facts=CashCartFacts(path);
        Sql(path,"CREATE TRIGGER reject_cash_pet BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'pet purchase rollback'); END");
        var rejected=await Run(owner,new LocalCashBuyCommand(720,[100000,105016]));
        Check.Equal(LocalCommerceStatus.PersistenceFailure,rejected.Result);Check.Equal(facts,CashCartFacts(path));
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
        using(var db=Open(path))using(var sql=db.CreateCommand()){sql.CommandText="SELECT next FROM local_asset_sequences WHERE name='pet_serial'";Check.Equal(1L,(long)sql.ExecuteScalar()!);}
        Sql(path,"DROP TRIGGER reject_cash_pet");
        var result=await Run(owner,new LocalCashBuyCommand(720,[100000,105016]));
        Check.Equal(LocalCommerceStatus.CashBought,result.Result);Check.Equal(10L,result.Assets!.Coin);
        Check.Equal(1u,result.Account.Selected!.Gameplay.SpecialAssets.Items.Single().Pet!.NativeSerial);
        var overflow=await Run(owner,new LocalCashBuyCommand(721,[105016,105016]));
        Check.Equal(LocalCommerceStatus.Rejected,overflow.Result);Check.Equal((ushort)11,overflow.Error);
    }
    private static async Task CashPackageStorage()
    {
        string path=Path.Combine(Program.Work,"cash-package-storage.db");await Seed(path);
        Sql(path,"UPDATE local_entry_accounts SET cera=50000,asset_revision=asset_revision+1");
        var catalog=CommerceTests.FixtureCatalog(cashServices:true);var store=new SqliteStateStore(path);
        var now=new DateTimeOffset(2026,10,19,5,59,59,TimeSpan.FromHours(8));
        LocalItemAsset committed;
        await using(var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,new Items(),new LocalEntryExecutor(store,new Characters()),clock:()=>now)))
        {
            await Enter(owner);var before=await store.ReadAssetsAsync(Account(owner),default);
            Check.Throws<InvalidDataException>(()=>catalog.ResolveCash(Account(owner).Selected!,108750));
            var doubled=await Run(owner,new LocalCashBuyCommand(730,[106036,106036]));Check.Equal(LocalCommerceStatus.Rejected,doubled.Result);
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
            Sql(path,"CREATE TRIGGER reject_cash_box BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'cash box rollback'); END");
            var failed=await Run(owner,new LocalCashBuyCommand(731,[100000,106036]));Check.Equal(LocalCommerceStatus.PersistenceFailure,failed.Result);
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
            using(var db=Open(path))using(var command=db.CreateCommand()){command.CommandText="SELECT COUNT(*) FROM local_cash_purchases";Check.Equal(0L,(long)command.ExecuteScalar()!);}
            Sql(path,"DROP TRIGGER reject_cash_box");
            var bought=await Run(owner,new LocalCashBuyCommand(731,[100000,106036]));Check.Equal(LocalCommerceStatus.CashBought,bought.Result);
            Check.Equal(48454L,bought.Assets!.Cera);Check.Equal(10L,bought.Assets.Coin);Check.Equal(1u,bought.Assets.CashPurchases[310].Count);
            committed=LocalItemRules.All(bought.Assets).Single();Check.Equal(490709749u,committed.Template.TemplateId);Check.Equal(1u,committed.Count);
            Check.Equal(15L,bought.Assets.Mileage);Check.Equal((ushort)3,committed.Slot);
            Check.Equal((byte)0,committed.Attributes.Binding);Check.Equal((long)int.MaxValue,committed.Attributes.ExpiresAt!.Value);
            Check.Equal(int.MaxValue,BinaryPrimitives.ReadInt32LittleEndian(committed.Raw119.AsSpan(56,4)));
            var replay=await Run(owner,new LocalCashBuyCommand(731,[100000,106036]));Check.Equal(LocalCommerceStatus.Replayed,replay.Result);
            Check.True(LocalItemRules.SameAssets(bought.Assets,replay.Assets!));
            var limited=await Run(owner,new LocalCashBuyCommand(732,106036));Check.Equal(LocalCommerceStatus.Rejected,limited.Result);
            Check.True(LocalItemRules.SameAssets(bought.Assets,await store.ReadAssetsAsync(Account(owner),default)));
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
        // A new owner and another character still share the account restriction ledger.
        await using var reopened=new GameSession(8,new LocalCommerceExecutor(store,catalog,new Items(),new LocalEntryExecutor(store,new Characters()),clock:()=>now));
        await Enter(reopened);var restored=await store.ReadAssetsAsync(Account(reopened),default);
        Check.True(LocalItemRules.Same(committed,LocalItemRules.All(restored).Single()));Check.Equal(1u,restored.CashPurchases[310].Count);
        Check.Equal(15L,restored.Mileage);
        await reopened.SubmitAsync(new LocalReturnCommand());
        await reopened.SubmitAsync(new LocalCreateCommand(0,"OTHER"));
        await reopened.SubmitAsync(new LocalSelectCommand(1));await reopened.SubmitAsync(new LocalTownSyncCommand());await reopened.SubmitAsync(new LocalTownSyncCommand());
        Check.Equal("OTHER",Account(reopened).Selected!.Name);
        var second=await Run(reopened,new LocalCashBuyCommand(733,106036));Check.Equal(LocalCommerceStatus.Rejected,second.Result);
        Check.Equal("Account cash purchase limit is reached",second.Reason);
        Check.Equal(1u,(await store.ReadAssetsAsync(Account(reopened),default)).CashPurchases[310].Count);
        now=now.AddSeconds(1);
        var nextWeek=await Run(reopened,new LocalCashBuyCommand(734,106036));Check.Equal(LocalCommerceStatus.CashBought,nextWeek.Result);
        Check.Equal(now.ToUnixTimeSeconds(),nextWeek.Assets!.CashPurchases[310].PeriodStart);
        Check.Equal(21L,nextWeek.Assets.Mileage);
        using(var db=Open(path))using(var sql=db.CreateCommand()){sql.CommandText="SELECT COUNT(*) FROM local_cash_purchases WHERE restriction_id=310";Check.Equal(2L,(long)sql.ExecuteScalar()!);}
    }
    private static void AssertCashLimitSnapshot(byte[] body)
    {
        Check.Equal(16,body.Length);Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(body));
        Check.Equal(310u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(4)));
        uint deadline=BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(8));
        Check.True(deadline>DateTimeOffset.UtcNow.ToUnixTimeSeconds() && deadline<=DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds());
        Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(12)));
    }
    private static async Task CashPackageTcp()
    {
        string folder=Path.Combine(Program.Work,"cash-package-tcp");Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"commerce.db");await Seed(path);
        Sql(path,"UPDATE local_entry_accounts SET cera=1000,asset_revision=asset_revision+1");
        await using var fixture=await Fixture.Create(folder,commerce:CommerceTests.FixtureCatalog(cashServices:true));
        using(var socket=await fixture.Open())
        {
            await Enter(socket);
            await Send(socket,64,CommerceTests.CashCartBody(106036),740);
            Check.Bytes(CashCartAck(106036,0,0),(await Expected(socket,1,64,740)).Body);
            await CheckCashBalances(socket,740,334,0,6);
            byte[] bag=(await Expected(socket,0,13,740)).Body;
            Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(5+2*119)));
            Check.Equal(490709749u,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(5+2*119+2)));
            Check.Equal(int.MaxValue,BinaryPrimitives.ReadInt32LittleEndian(bag.AsSpan(5+2*119+56)));
            AssertCashLimitSnapshot((await Expected(socket,0,851,740)).Body);await CashCartBarrier(socket,741);
            await Send(socket,64,CommerceTests.CashCartBody(106036),742);
            Check.Bytes(CashCartFailure(106036,20),(await Expected(socket,1,64,742)).Body);await CashCartBarrier(socket,743);
        }
        using var reconnect=await fixture.Open();await Enter(reconnect,cashLimits:true);
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        Check.Equal(334L,saved.Cera);Check.Equal(6L,saved.Mileage);
    }
}
