using System.Buffers.Binary;
using System.Collections.Immutable;
using Microsoft.Extensions.Configuration;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static IEnumerable<(string,Func<Task>)> CashPackageUseCases()
    {
        yield return("Autumn package PVF C64 gift tiers coupons capacity replay and SQLite",AutumnPackage);
        yield return("Cash package open native510 vectors and exact expiry reward contract",()=>{PackageUseVectors();return Task.CompletedTask;});
        yield return("Cash package open SQLite debit rewards rollback capacity replay and reconnect",()=>PackageUseStorage());
        yield return("Cash package open real TCP ACK before replacement slot full bag and reconnect",()=>PackageUseTcp());
        yield return("Saint package open SQLite complete ten rewards mixed bags rollback replay and reconnect",()=>PackageUseStorage(true));
        yield return("Saint package open real TCP ACK before ten intact rewards and reconnect",()=>PackageUseTcp(true));
        yield return("Cash disguise purchase complete bonuses rollback capacity replay and TCP",DisguisePurchase);
    }
    private static async Task AutumnPackage()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(pvf);bool strict=ResourcePins.Strict;
        try{ResourcePins.Strict=config.Settings.GetValue("Resources:StrictContentPins",true);catalog.Prepare();}
        finally{ResourcePins.Strict=strict;}
        var items=new LocalPvfItemTemplates(pvf);items.Prepare([490709585]);
        string path=Path.Combine(Program.Work,"autumn-package-"+Guid.NewGuid().ToString("N")+".db");
        await Seed(path);Sql(path,"UPDATE local_entry_accounts SET cera=371800,asset_revision=asset_revision+1");
        var store=new SqliteStateStore(path);
        await using var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,items,new LocalEntryExecutor(store,new Characters())));
        await Enter(owner);
        var first=await Run(owner,new LocalCashBuyCommand(301,106034));
        Check.True(first.Result==LocalCommerceStatus.CashBought,first.Reason??first.Status);
        Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,new LocalCashBuyCommand(301,106034))).Result);
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalCashBuyCommand(302,108750))).Result);
        var account=Account(owner);var before=await store.ReadAssetsAsync(account,default);
        Check.Equal(1u,before.CashPurchases[106034].Count);
        var now=DateTimeOffset.UtcNow;
        foreach(uint sku in new uint[]{108749,108750})
        {
            var offer=catalog.ResolveCash(account.Selected!,sku);
            var coupon=offer.RequiredCouponTemplates.First();
            var row=CashCouponPurchaseTests.Asset(coupon,1,65,now);
            var input=before with {Items=before.Items.Add(row)};
            var cart=LocalCashCartRules.Plan(account,input,[CashCouponPurchaseTests.Line(sku,coupon.TemplateId,row.Slot)],now,catalog,items,null);
            Check.Equal(2u,cart.Assets.CashPurchases[106034].Count);
            Check.True(cart.Assets.Items.Any(i=>i.Template.TemplateId==490709643));
        }
        var used=before.Items.Select(i=>i.Slot).ToHashSet();
        var full=before with {Items=before.Items.AddRange(Enumerable.Range(3,6).Concat(Enumerable.Range(65,32)).Where(s=>!used.Contains((ushort)s))
            .Select(s=>new LocalItemAsset(Guid.NewGuid(),new Items().Get(10)!,5,0,(ushort)s,new(0,0),new byte[119].ToImmutableArray(),[])))};
        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(account,full,[new(106034,0,255,0)],now,catalog,items,null));
        var more=await Run(owner,new LocalCashBuyCommand(303,Enumerable.Repeat(106034u,10).ToImmutableArray()));
        Check.True(more.Result==LocalCommerceStatus.CashBought,more.Reason??more.Status);
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalCashBuyCommand(304,106034))).Result);
        var saved=await store.ReadAssetsAsync(Account(owner),default);
        Check.Equal(11u,saved.CashPurchases[106034].Count);
        Check.True(saved.Cera==0);
        for(uint i=490709642;i<=490709651;i++)Check.Equal(1u,saved.Items.Single(r=>r.Template.TemplateId==i).Count);
        Check.Equal(100u,saved.Items.Single(r=>r.Template.TemplateId==490709629).Count);
    }
    private static void PackageUseVectors()
    {
        Check.Equal((ushort)67,LocalCommercePackets.ReadCashPackageOpen(Convert.FromHexString("430000")));
        Check.Bytes(Convert.FromHexString("014300"),LocalCommercePackets.CashPackageOpened(67));
        Check.Bytes(Convert.FromHexString("001600"),LocalCommercePackets.Rejected(22));
        foreach(string bad in new[]{"4300","43000000","4300010100000000","400000"})
            Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadCashPackageOpen(Convert.FromHexString(bad)));
        var package=CommerceTests.FixtureCatalog(cashServices:true).ResolvePackage(490709749);
        Check.Equal(3,package.Contents.Length);Check.Equal((byte)100,package.Contents[1].Template.MinimumLevel);
        Check.Equal((long)int.MaxValue,package.Contents[0].Template.ResourceExpiration!.Value);
        Check.Equal((long)int.MaxValue,package.Contents[1].Template.ResourceExpiration!.Value);
        Check.Equal(2u,package.Contents[1].Count);
        var reward=package.Contents[0].Template;var raw=new byte[119];BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),int.MaxValue);
        var row=new LocalItemAsset(Guid.NewGuid(),reward,1,0,65,new(0,0,ExpiresAt:int.MaxValue),raw.ToImmutableArray(),[]);
        Check.True(LocalItemRules.OrdinaryNew(row));Check.True(!LocalItemRules.OrdinaryNew(row with {Attributes=row.Attributes with {ExpiresAt=int.MaxValue-1}}));
        raw[60]=1;Check.True(!LocalItemRules.OrdinaryNew(row with {Raw119=raw.ToImmutableArray()}));
    }
    private static async Task PackageUseStorage(bool saint=false)
    {
        string path=Path.Combine(Program.Work,saint?"saint-use-storage.db":"package-use-storage.db");await Seed(path);
        Sql(path,"UPDATE local_entry_accounts SET cera=40000,asset_revision=asset_revision+1");
        var store=new SqliteStateStore(path);var catalog=CommerceTests.FixtureCatalog(cashServices:true,saintPackage:saint);LocalAssetsSnapshot committed;
        await using(var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,new Items(),new LocalEntryExecutor(store,new Characters()))))
        {
            await Enter(owner);var bought=await Run(owner,new LocalCashBuyCommand(800,saint?106034u:106036u));
            var before=bought.Assets!;var source=before.Items.Single();
            var fill=before with {Items=before.Items.AddRange(Enumerable.Range(4,5).Concat(Enumerable.Range(65,32)).Select(slot=>new LocalItemAsset(Guid.NewGuid(),new Items().Get(10)!,5,0,(ushort)slot,new(0,0),new byte[119].ToImmutableArray(),[])))};
            Check.Throws<InvalidDataException>(()=>LocalCashPackageRules.Open(Account(owner),fill,source.Slot,catalog.ResolvePackage(source.Template.TemplateId),DateTimeOffset.UtcNow));
            Check.Throws<InvalidDataException>(()=>LocalCashPackageRules.Open(Account(owner),before with {Items=[source with {Attributes=source.Attributes with {Locked=true}}]},source.Slot,catalog.ResolvePackage(source.Template.TemplateId),DateTimeOffset.UtcNow));
            Check.Throws<InvalidDataException>(()=>LocalCashPackageRules.Open(Account(owner),before,source.Slot,catalog.ResolvePackage(source.Template.TemplateId),DateTimeOffset.FromUnixTimeSeconds(int.MaxValue)));
            if(saint)
            {
                var material=catalog.ResolvePackage(490709585).Contents.Single(row=>row.Template.TemplateId==490709628).Template;
                var raw=new byte[119];BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)material.ResourceExpiration!.Value));
                var fullMaterials=before with {Items=before.Items.AddRange(Enumerable.Range(121,32).Select(slot=>
                    new LocalItemAsset(Guid.NewGuid(),material,material.StackLimit,0,(ushort)slot,new(0,0,ExpiresAt:material.ResourceExpiration),raw.ToImmutableArray(),[])))};
                Check.Throws<InvalidDataException>(()=>LocalCashPackageRules.Open(Account(owner),fullMaterials,source.Slot,catalog.ResolvePackage(490709585),DateTimeOffset.UtcNow));
            }
            Sql(path,"CREATE TRIGGER reject_package_reward BEFORE INSERT ON local_item_assets WHEN json_extract(NEW.template_json,'$.TemplateId')="+(saint?490709625:490709751)+" BEGIN SELECT RAISE(ABORT,'package rollback'); END");
            var failed=await Run(owner,new LocalCashPackageOpenCommand(801,source.Slot));Check.True(failed.Result==LocalCommerceStatus.PersistenceFailure,failed.Result+": "+failed.Reason);
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
            Sql(path,"DROP TRIGGER reject_package_reward");
            var opened=await Run(owner,new LocalCashPackageOpenCommand(801,source.Slot));Check.Equal(LocalCommerceStatus.PackageOpened,opened.Result);
            committed=opened.Assets!;Check.Equal(saint?10:3,committed.Items.Length);Check.Equal(saint?14u:4u,committed.Items.Aggregate(0u,(n,r)=>n+r.Count));
            Check.Equal(before.Cera,committed.Cera);Check.True(committed.Items.All(r=>r.InstanceId!=source.InstanceId));
            Check.Equal(saint?5u:2u,committed.Items.Single(r=>r.Template.TemplateId==(saint?490709628u:490709751u)).Count);
            if(saint)
            {
                Check.Equal((ushort)121,committed.Items.Single(r=>r.Template.TemplateId==490709628).Slot);
                Check.True(committed.Items.Where(r=>r.Template.TemplateId!=490709628).Select(r=>r.Slot).Order().SequenceEqual(new ushort[]{3,4,5,6,7,8,65,66,67}));
                Check.Equal((long)int.MaxValue,committed.Items.Single(r=>r.Template.TemplateId==490709586).Attributes.ExpiresAt!.Value);
                foreach(var row in committed.Items)
                {
                    Check.True(LocalItemRules.OrdinaryNew(row));Check.Equal((byte)0,row.Raw119[13]);
                    Check.Equal((int)row.Attributes.ExpiresAt!.Value,BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan(56,4)));
                }
            }
            Check.True(committed.Items.All(r=>r.Attributes.ExpiresAt==r.Template.ResourceExpiration));
            Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,new LocalCashPackageOpenCommand(801,source.Slot))).Result);
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalCashPackageOpenCommand(802,source.Slot))).Result);
            Check.True(LocalItemRules.SameAssets(committed,await store.ReadAssetsAsync(Account(owner),default)));
        }
        await using var reopened=new GameSession(8,new LocalCommerceExecutor(store,catalog,new Items(),new LocalEntryExecutor(store,new Characters())));
        await Enter(reopened);var restored=await store.ReadAssetsAsync(Account(reopened),default);
        foreach(var row in committed.Items)Check.True(LocalItemRules.Same(row,restored.Items.Single(r=>r.InstanceId==row.InstanceId)));
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(reopened,new LocalCashPackageOpenCommand(801,3))).Result);
    }
    private static async Task PackageUseTcp(bool saint=false)
    {
        string folder=Path.Combine(Program.Work,saint?"saint-use-tcp":"package-use-tcp");Directory.CreateDirectory(folder);string path=Path.Combine(folder,"commerce.db");
        await Seed(path);Sql(path,"UPDATE local_entry_accounts SET cera="+(saint?80000:40000)+",asset_revision=asset_revision+1");
        await using var fixture=await Fixture.Create(folder,commerce:CommerceTests.FixtureCatalog(cashServices:true,saintPackage:saint));
        using(var socket=await fixture.Open())
        {
            await Enter(socket);await Send(socket,64,CommerceTests.CashCartBody(saint?106034u:106036u),810);
            await Expected(socket,1,64,810);await CheckCashBalances(socket,810,saint?46200u:39334u,0,saint?338u:6u);await Expected(socket,0,13,810);
            if(!saint)await Expected(socket,0,851,810);
            await Send(socket,510,Convert.FromHexString("030000"),811);
            if(saint)
            {
                byte[] first=await SaintPackageProjection(socket,811);
                await Send(socket,510,Convert.FromHexString("030000"),811);
                Check.Bytes(first,await SaintPackageProjection(socket,811));
                // A second opening reports this package's quantities but publishes the absolute merged stacks.
                await Send(socket,64,CommerceTests.CashCartBody(106034),812);
                await Expected(socket,1,64,812);await CheckCashBalances(socket,812,12400,338,676);await Expected(socket,0,13,812);
                var purchased=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
                ushort source=purchased.Items.Single(r=>r.Template.TemplateId==490709585).Slot;
                await Send(socket,510,new PacketWriter().U16(source).U8(0).Bytes(),813);
                await SaintPackageProjection(socket,813,source,true);
            }
            else
            {
                Check.Bytes(Convert.FromHexString("010300"),(await Expected(socket,1,510,811)).Body);
                byte[] bag=(await Expected(socket,0,13,811)).Body;Check.Equal((ushort)5,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3)));
                Check.Equal(490709750u,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(5+2*119+2)));
            }
            await CashCartBarrier(socket,814);
        }
        using var reconnected=await fixture.Open();await Enter(reconnected,cashLimits:!saint);
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(saint?10:3,saved.Items.Length);
        if(saint)Check.Equal(10u,saved.Items.Single(r=>r.Template.TemplateId==490709628).Count);
        await Send(reconnected,510,Convert.FromHexString("030000"),815);
        Check.Bytes(Convert.FromHexString("000400"),(await Expected(reconnected,1,510,815)).Body);await CashCartBarrier(reconnected,816);
    }
    private static async Task<byte[]> SaintPackageProjection(System.Net.Sockets.Socket socket,ushort sequence,ushort source=3,bool merged=false)
    {
        var expected=new PacketWriter().U8(1).U8(0).U32(490709585).U16(source).U32(1).U32(0).U16(10);
        for(uint id=490709620;id<=490709628;id++)expected.U32(id).U32(id==490709628?5u:1u).U16(0);
        expected.U32(490709586).U32(1).U16(0);
        Check.Bytes(expected.Bytes(),(await Expected(socket,1,160,sequence)).Body);
        byte[] delta=(await Expected(socket,0,14,sequence)).Body;
        byte count=merged?(byte)11:(byte)10;
        Check.Equal(3+count*119,delta.Length);Check.Bytes([0,count,0],delta[..3]);
        Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(3)));
        Check.Equal(490709620u,BinaryPrimitives.ReadUInt32LittleEndian(delta.AsSpan(5)));
        Check.Equal(490709628u,BinaryPrimitives.ReadUInt32LittleEndian(delta.AsSpan(5+9*119)));
        Check.Equal(merged?10u:5u,BinaryPrimitives.ReadUInt32LittleEndian(delta.AsSpan(9+9*119)));
        if(merged)
        {
            Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(delta.AsSpan(9)));
            Check.Equal(source,BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(3+10*119)));
            Check.Equal(uint.MaxValue,BinaryPrimitives.ReadUInt32LittleEndian(delta.AsSpan(5+10*119)));
        }
        Check.Bytes([45,0,0],(await Expected(socket,0,13,sequence)).Body);
        Check.Bytes([44,0,0],(await Expected(socket,0,13,sequence)).Body);
        return delta;
    }
    private static async Task DisguisePurchase()
    {
        string folder=Path.Combine(Program.Work,"cash-disguise-tcp");Directory.CreateDirectory(folder);string path=Path.Combine(folder,"commerce.db");
        await Seed(path);Sql(path,"UPDATE local_entry_accounts SET cera=60000,asset_revision=asset_revision+1");
        await using var fixture=await Fixture.Create(folder,commerce:CommerceTests.FixtureCatalog(cashServices:true));
        using var socket=await fixture.Open();await Enter(socket);string before=CashCartFacts(path);
        Sql(path,"CREATE TRIGGER reject_disguise_bonus BEFORE INSERT ON local_item_assets WHEN json_extract(NEW.template_json,'$.TemplateId')=490708134 BEGIN SELECT RAISE(ABORT,'bonus rollback'); END");
        await Send(socket,64,CommerceTests.CashCartBody(105875),820);
        Check.Bytes(CashCartFailure(105875,20),(await Expected(socket,1,64,820)).Body);await CashCartBarrier(socket,821);Check.Equal(before,CashCartFacts(path));
        Sql(path,"DROP TRIGGER reject_disguise_bonus");
        await Send(socket,64,CommerceTests.CashCartBody(105875),822);
        Check.Bytes(CashCartAck(105875,0,0),(await Expected(socket,1,64,822)).Body);
        await CheckCashBalances(socket,822,10000,0,500);
        var bag=(await Expected(socket,0,13,822)).Body;await CashCartBarrier(socket,823);
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(3,saved.Items.Length);
        Check.Equal(10000L,saved.Cera);Check.Equal(500L,saved.Mileage);
        foreach(uint id in new uint[]{490708126,490708133,490708134})Check.Equal(100u,saved.Items.Single(r=>r.Template.TemplateId==id).Count);
        Check.Equal((ushort)3,saved.Items.Single(r=>r.Template.TemplateId==490708126).Slot);
        Check.Equal((ushort)4,saved.Items.Single(r=>r.Template.TemplateId==490708133).Slot);
        Check.Equal((ushort)121,saved.Items.Single(r=>r.Template.TemplateId==490708134).Slot);
        await Send(socket,64,CommerceTests.CashCartBody(105875),822);
        Check.Bytes(CashCartAck(105875,0,0),(await Expected(socket,1,64,822)).Body);
        await CheckCashBalances(socket,822,10000,500,500);Check.Bytes(bag,(await Expected(socket,0,13,822)).Body);
        await CashCartBarrier(socket,824);Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
    }
}
