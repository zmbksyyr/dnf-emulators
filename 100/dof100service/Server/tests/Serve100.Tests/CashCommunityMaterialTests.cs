using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CashCommunityMaterialTests
{
    private const uint Sku=700401,Source=822201;
    private const string Definition="[name]\n`Community material`\n[grade]\n1\n[rarity]\n1\n[stackable type]\n`[material]` 0\n[attach type]\n`[trade]`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[stack limit]\n1000\n[impossible contents]\n`gift`\n[/impossible contents]\n";
    private const uint Discount=102401,Regular=102463,Letter=2683401;
    private static LocalItemTemplate Material(uint id)=>LocalPvfGiftItemTemplates.Parse(id,false,Definition,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Definition))));
    private static LocalCommerceCatalog Catalog(string row="700401 822201 0 0 37 `one` 0 0 -1 -1 255",string policy="",string? definition=null,string bonus="",string coupon="",uint source=Source)
        =>CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            texts["etc/(r)cerashop.etc"]+="\n[community package]\n"+row+"\n[/community package]\n"+policy;
            texts["stackable/community-material.stk"]=definition??Definition;
            ((Dictionary<long,string>)indices["stackable"])[source]="stackable/community-material.stk";
            texts["etc/chn_cerashop_multibonus.etc"]=bonus;texts["etc/chn_coupon.etc"]=coupon;
        });
    private static LocalCharacter Character=>new(1,0,"test",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
    private sealed class Items(uint source=Source):ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id==source?Material(id):null;}
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Community eleven-field material checkout freezes complete source count1 without requiring a use owner",Resources);
        yield return("Community material SQLite CERA grant rollback replay and cold reconnect preserve the acquired identity",Storage);
        yield return("Wedding letter C64 discount requires exact lifetime policy and individual checkout",WeddingPolicy);
        yield return("Wedding letter SQLite rollback replay reconnect and lifetime limit per character preserve regular sales",WeddingStorage);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual community material Wedding letter 102401 and 102463 share one material with separate prices and limits",Actual);}
    private static Task Resources()
    {
        var catalog=Catalog();var offer=catalog.ResolveCash(Character,Sku);Check.Equal(Source,offer.TemplateId);Check.Equal(1u,offer.Count);Check.Equal(37u,offer.Cera);
        Check.True(catalog.TemplateIds.Contains(Source));Check.True(catalog.FindGiftBox(Source) is null);
        Check.Equal(822201u,Catalog("700402 822201 0 0 11 `another` 0 0 -1 -1 255").ResolveCash(Character,700402).TemplateId);
        foreach(string row in new[]{"700401 822201 1 0 37 `x` 0 0 -1 -1 255","700401 822201 0 1 37 `x` 0 0 -1 -1 255",
            "700401 822201 0 0 0 `x` 0 0 -1 -1 255","700401 822201 0 0 37 `x` 99 0 -1 -1 255",
            "700401 822201 0 0 37 `x` 101 0 -1 -1 255","700401 822201 0 0 37 `x` 0 70200 -1 -1 255",
            "700401 822201 0 0 37 `x` 0 0 1 -1 255","700401 822201 0 0 37 `x` 0 0 -1 1 255","700401 822201 0 0 37 `x` 0 0 -1 -1 0"})
            Check.Throws<InvalidDataException>(()=>Catalog(row).ResolveCash(Character,Sku));
        foreach(string policy in new[]{"[buy restrict item]\n79 700401 0 1 0\n[/buy restrict item]\n",
            "[discount list]\n700401 40\n[/discount list]\n","[buy only cera point]\n822201\n[/buy only cera point]\n",
            "[not stackable buy]\n700401\n[/not stackable buy]\n"})
            Check.Throws<InvalidDataException>(()=>Catalog(policy:policy).ResolveCash(Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(bonus:"700401 1").ResolveCash(Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(coupon:"[coupon]\n1 2 700401\n[/coupon]\n").ResolveCash(Character,Sku));
        foreach(string definition in new[]{Definition.Replace("`[material]` 0","`[cera package]` 0"),
            Definition+"[purchase limit]\n`account` `monthly` 1\n[/purchase limit]\n",Definition+"[usable from]\n1\n"})
            Check.Throws<InvalidDataException>(()=>Catalog(definition:definition).ResolveCash(Character,Sku));
        byte[] request=new PacketWriter().U8(0).U8(0).U8(1).U8(0).U8(0).U8(255).U8(0).U32(Sku).U8(0).U8(0).U32(0).U16(0).Bytes();
        Check.Equal(Sku,LocalCommercePackets.ReadCash(request));Check.Equal(19,request.Length);
        Check.Bytes(LocalCommercePackets.CashBought(Sku),LocalCommercePackets.CashBought(Sku,0,0,-1));
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        var f=await QuestCinematicTests.Fixture.Create("community-material");
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Cera:100)),default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var executor=new LocalCommerceExecutor(f.Store,Catalog(),new Items(),new FoundationExecutor());LocalCommerceReplay? replay=null;
        async Task<LocalCommerceOutcome> Buy(ushort sequence)
        {
            var context=f.Context();if(replay is not null)context=new(f.Account.OwnerGuid,context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay),replay)});
            var effect=await executor.ExecuteAsync(new LocalCashBuyCommand(sequence,Sku),context,default);using var prepared=effect.Prepared;
            var publication=prepared?.Success??effect;if(prepared?.Commit() is {} failure)publication=failure;
            var result=(LocalCommerceOutcome)publication.Outcome!;if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;replay=result.Replay;}return result;
        }
        f.Sql("CREATE TRIGGER reject_community_material BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'community material rollback'); END");
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Buy(1)).Result);Check.Equal(100L,(await f.Store.ReadAssetsAsync(f.Account,default)).Cera);
        Check.True((await f.Store.ReadAssetsAsync(f.Account,default)).Items.IsEmpty);f.Sql("DROP TRIGGER reject_community_material");
        Check.Equal(LocalCommerceStatus.CashBought,(await Buy(2)).Result);var source=f.Assets.Items.Single();Check.Equal(Source,source.Template.TemplateId);
        Check.Equal(1u,source.Count);Check.Equal(63L,f.Assets.Cera);Check.True(LocalItemRules.SameBoxSourceTemplate(Material(Source),source.Template));
        long revision=f.Assets.Revision;Check.Equal(LocalCommerceStatus.Replayed,(await Buy(2)).Result);Check.Equal(revision,f.Assets.Revision);
        await f.Reconnect(Guid.NewGuid());Check.Equal(63L,f.Assets.Cera);Check.True(LocalItemRules.Same(source,f.Assets.Items.Single()));
    }
    private const string DiscountRow="102401 2683401 0 0 14888 `letter` 101 0 -1 -1 255";
    private const string RegularRow="102463 2683401 0 0 32740 `letter` 0 0 -1 -1 255";
    private static LocalCommerceCatalog WeddingCatalog(string row=DiscountRow,string limit="79 102401 0 1 0")
        =>Catalog(row+"\n"+RegularRow,"[buy restrict item]\n"+limit+"\n[/buy restrict item]\n",source:Letter);
    private static void WeddingOffers(LocalCashOffer first,LocalCashOffer regular)
    {
        Check.True(first is {Commodity:Discount,TemplateId:Letter,Count:1,Cera:14888,CharacterRestriction:79,
            CharacterDailyLimit:1,CharacterPeriod:LocalCashPurchasePeriod.Lifetime,AccountRestriction:0});
        Check.True(regular is {Commodity:Regular,TemplateId:Letter,Count:1,Cera:32740,CharacterRestriction:0,AccountRestriction:0});
    }
    private static Task WeddingPolicy()
    {
        var catalog=WeddingCatalog();
        WeddingOffers(catalog.ResolveCash(Character,Discount),catalog.ResolveCash(Character,Regular));
        foreach(var limit in new[]{"","78 102401 0 1 0","79 102401 1 1 0","79 102401 0 2 0","79 102401 0 1 1",
            "79 102401 0 1 0\n79 102401 0 1 0"})
            Check.Throws<InvalidDataException>(()=>WeddingCatalog(limit:limit).ResolveCash(Character,Discount));
        foreach(var row in new[]{DiscountRow.Replace("14888","14887"),DiscountRow.Replace(" 101 "," 0 "),DiscountRow.Replace("2683401","2683402")})
            Check.Throws<InvalidDataException>(()=>WeddingCatalog(row).ResolveCash(Character,Discount));
        return Task.CompletedTask;
    }
    private static async Task WeddingStorage()
    {
        var f=await QuestCinematicTests.Fixture.Create("wedding-letter");
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Cera:150000)),default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var now=DateTimeOffset.UtcNow;
        var executor=new LocalCommerceExecutor(f.Store,WeddingCatalog(),new Items(Letter),new FoundationExecutor(),clock:()=>now);
        LocalCommerceReplay? replay=null;
        async Task<LocalCommerceStatus> Buy(LocalCashBuyCommand command)
        {
            var context=f.Context();
            if(replay is not null)context=new(f.Account.OwnerGuid,context.Snapshot with
                {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay),replay)});
            var effect=await executor.ExecuteAsync(command,context,default);using var prepared=effect.Prepared;
            var publication=prepared?.Success??effect;if(prepared?.Commit() is {} failure)publication=failure;
            var result=(LocalCommerceOutcome)publication.Outcome!;
            if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;replay=result.Replay;}
            return result.Result;
        }
        string before=f.Facts();
        Check.Equal(LocalCommerceStatus.Rejected,await Buy(new(1,[Discount,Discount])));
        Check.Equal(LocalCommerceStatus.Rejected,await Buy(new(2,[Regular,Discount])));
        Check.Equal(LocalCommerceStatus.Rejected,await Buy(new(3,Discount){Selections=[new(Discount,0,255,0){CouponTemplate=42,CouponSlot=1}]}));
        Check.Equal(before,f.Facts());
        f.Sql("CREATE TRIGGER reject_letter BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'letter rollback'); END");
        Check.Equal(LocalCommerceStatus.PersistenceFailure,await Buy(new(4,Discount)));
        Check.Equal(before,f.Facts());
        Check.Equal(150000L,(await f.Store.ReadAssetsAsync(f.Account,default)).Cera);
        f.Sql("DROP TRIGGER reject_letter");
        Check.Equal(LocalCommerceStatus.CashBought,await Buy(new(5,Discount)));
        Check.Equal(135112L,f.Assets.Cera);
        Check.True(f.Assets.Items.Single() is {Template.TemplateId:Letter,Count:1});
        Check.Equal(new LocalCashPurchaseCount(1,1),f.Account.Selected!.Gameplay.CharacterCashPurchases[79]);
        Check.True(!f.Assets.CashPurchases.ContainsKey(79));
        string paid=f.Facts();
        Check.Equal(LocalCommerceStatus.Replayed,await Buy(new(5,Discount)));
        Check.Equal(LocalCommerceStatus.Rejected,await Buy(new(6,Discount)));
        Check.Equal(paid,f.Facts());
        await f.Reconnect(Guid.NewGuid());replay=null;now=now.AddYears(1);
        Check.Equal(LocalCommerceStatus.Rejected,await Buy(new(7,Discount)));
        Check.Equal(LocalCommerceStatus.CashBought,await Buy(new(8,Regular)));
        Check.Equal(LocalCommerceStatus.CashBought,await Buy(new(9,Regular)));
        Check.Equal(69632L,f.Assets.Cera);
        Check.True(f.Assets.Items.Single() is {Template.TemplateId:Letter,Count:3});
        var first=f.Account.Selected!;
        using(var list=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
        {list.Commit();f.Account=list.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
            {Stats=first.Stats,Gameplay=first.Gameplay with {CharacterCashPurchases=ImmutableDictionary<uint,LocalCashPurchaseCount>.Empty}};
        using(var create=await f.Store.PrepareCreateAsync(f.Account,"LetterTwo",template,2,default))
        {create.Commit();f.Account=create.Proposed;}
        using(var select=await f.Store.PrepareSaveAsync(f.Account,f.Account with
            {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single(c=>c.Id!=first.Id)},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);replay=null;
        Check.True(!f.Account.Selected!.Gameplay.CharacterCashPurchases.ContainsKey(79));
        Check.Equal(LocalCommerceStatus.CashBought,await Buy(new(10,Discount)));
        Check.Equal(54744L,f.Assets.Cera);
        Check.True(f.Account.Characters.All(c=>c.Gameplay.CharacterCashPurchases[79]==new LocalCashPurchaseCount(1,1)));
        Check.Equal(LocalCommerceStatus.Rejected,await Buy(new(11,Discount)));
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var resources=new CommerceResourceTexts(provider);var gifts=new LocalPvfGiftBoxCatalog(resources);
        var offers=LocalPvfCashCommunityMaterialCatalog.Prepare(resources,gifts,new HashSet<uint>());
        Check.Equal(2,offers.Length);WeddingOffers(offers.Single(x=>x.Commodity==Discount),offers.Single(x=>x.Commodity==Regular));
        Check.True(gifts.Templates.ContainsKey(2683401));
        var source=gifts.Templates[2683401];Check.Equal((ushort)1000,checked((ushort)source.StackLimit));Check.Equal(0u,source.RelativeLifetimeSeconds);
        Check.True(source.ResourceExpiration is null);Check.True(gifts.Get(2683401) is null);
        var catalog=new LocalCommerceCatalog(provider);bool strict=ResourcePins.Strict;
        try{ResourcePins.Strict=!string.Equals(config.Settings["Resources:StrictContentPins"],"false",StringComparison.OrdinalIgnoreCase);catalog.Prepare();}
        finally{ResourcePins.Strict=strict;}
        WeddingOffers(catalog.ResolveCash(Character,Discount),catalog.ResolveCash(Character,Regular));
        Check.Equal(new LocalCashPurchasePolicy(1,LocalCashPurchasePeriod.Lifetime),catalog.CharacterCashPurchasePolicies[79]);
        return Task.CompletedTask;
    }
}
