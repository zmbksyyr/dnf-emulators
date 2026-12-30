using System.Collections.Immutable;
using Microsoft.Extensions.Configuration;
using Serve100.Host;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class NpcPurchaseTests
{
    internal static readonly DateTimeOffset Now=new(2026,10,23,16,0,0,TimeSpan.FromHours(8));
    internal static LocalCommerceCatalog Catalog(string quota="",bool common=true,string suffix="",bool commonProduct=false)
        =>CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            texts["stackable/local.stk"]+="[stack limit]\n5\n[usable period]\n3\n[need material]\n11 3"+(common?" 12 2":"")+"\n[/need material]\n"+quota+suffix;
            if(commonProduct)texts["stackable/local.stk"]=texts["stackable/local.stk"].Replace("`[waste]` 0","`[material]` 0")+"[attach type]\n`[account]`\n[stack in account common item inventory]\n";
            foreach(var (id,definition) in new[]{(11L,"[stack limit]\n5\n"),(12L,"[stack limit]\n1000\n[stack in account common item inventory]\n")})
            {
                string path=$"stackable/payment-{id}.stk";
                texts[path]="[stackable type]\n`[material]` 0\n[attach type]\n`[account]`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n"+definition;
                ((Dictionary<long,string>)indices["stackable"])[id]=path;
            }
        });
    internal static string Quota(bool account,string period)=>$"[purchase limit]\n`{(account?"account":"character")}` `{period}` 3\n[/purchase limit]\n";
    internal sealed class Items(LocalNpcOffer offer):ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id==offer.TemplateId?offer.Purchase!.Product:
            offer.Purchase!.Payments.FirstOrDefault(p=>p.Template.TemplateId==id)?.Template;
    }
    internal static LocalNpcOffer Offer(LocalCommerceCatalog catalog,LocalCharacter character)=>catalog.ResolveNpc(character,1,2,10);
    internal static async Task Seed(QuestCinematicTests.Fixture f,LocalCommerceCatalog catalog,DateTimeOffset now,uint material=30)
    {
        await f.Position(38,0,100,100);var offer=Offer(catalog,f.Account.Selected!);
        var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            offer.Purchase!.Payments.Select(p=>LocalGiftBoxRules.Grant(p.Template,material,now)).ToImmutableArray(),new(Gold:500));
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
    }
    internal static LocalCommerceExecutor Executor(QuestCinematicTests.Fixture f,LocalCommerceCatalog catalog,Func<DateTimeOffset> clock)
        =>new(f.Store,catalog,new Items(Offer(catalog,f.Account.Selected!)),new FoundationExecutor(),clock:clock);
    internal static async Task<LocalCommerceOutcome> Buy(QuestCinematicTests.Fixture f,LocalCommerceExecutor executor,LocalNpcBuyCommand request)
    {
        var effect=await executor.ExecuteAsync(request,f.Context(),default);using var prepared=effect.Prepared;
        Check.True(prepared is not null);Check.True(prepared!.Commit() is null);
        var outcome=(LocalCommerceOutcome)prepared.Success.Outcome!;Check.Equal(LocalCommerceStatus.Bought,outcome.Result);
        f.Account=outcome.Account;f.Assets=outcome.Assets!;return outcome;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("NPC exchange alternatives, refunds, event awards and guild qualification preserve payment semantics",SpecialPurchases);
        yield return("NPC exchange subtypes preserve product and payment roles and consume the exact intact material",ExchangeSubtypes);
        yield return("NPC purchase mixed gold material stacks common currency complete expiry and eligibility",Payments);
        yield return("NPC guild coin final quest classification debits character inventory and rejects changed duplicate types",GuildPayment);
        yield return("NPC account and character daily weekly monthly lifetime quotas persist quantities independently",Quotas);
        yield return("NPC simultaneous character daily and account weekly quotas share one commit and reset independently",CombinedQuotas);
        yield return("NPC purchase quota SQL rollback stale owner replay and prepared period cancellation",Transactions);
        yield return("NPC purchase707 independent four-group bytes validation and legacy quota meaning",WireAndResources);
        yield return("NPC shop original hidden tab indices flat job pages and nonproduct markers preserve qualification",ShopPages);
        yield return("NPC purchase real TCP common currency without quota and character quota cold reconnect",CommerceIntegrationTests.NpcPurchasesTcp);
        yield return("NPC purchase real TCP account common product ACK row and45 snapshot cold reconnect",CommerceIntegrationTests.NpcCommonProductTcp);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Daphne actual avatar shop accepts skipped-story characters and debits crystal fragments once",Daphne);
        yield return("NPC actual regional PVF material costs and period quotas retain complete templates",Actual);
        yield return("NPC trading system C21 Pumpkin Ball validates scene price and daily account quota",Trading);
        yield return("Raid shop refunds return the purchase quota of the original box",RaidRefund);
        yield return("Raid shop C21 purchases every ticket box in its own lobby with actual PVF costs",RaidBoxes);
    }
    private static Task Daphne()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);bool strict=ResourcePins.Strict;
        try{ResourcePins.Strict=config.Settings.GetValue("Resources:StrictContentPins",true);catalog.Prepare();}
        finally{ResourcePins.Strict=strict;}
        var buyer=TownRouteCatalogTests.Character(100) with {Town=40,Area=3};
        var account=new LocalAccountSnapshot("daphne",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[buyer],buyer);
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,1,buyer.Id,0,[]);
        var items=new LocalPvfItemTemplates(provider);
        foreach(var (product,currency,cost) in new (uint,uint,uint)[]{
            (490706388,490706389,20),(490706392,490706389,200),(490706389,490016826,100)})
        {
            var offer=catalog.ResolveNpc(buyer,30,33,product);
            Check.Equal(0u,offer.UnitPrice);
            var payment=offer.Purchase!.Payments.Single();
            Check.Equal(currency,payment.Template.TemplateId);Check.Equal(cost,payment.Count);
            items.PrepareGm(currency);
            var paid=LocalAssetsRules.PlanGrant(account,empty,LocalGiftBoxRules.Grant(items.GetGm(currency)!,cost,Now));
            // Model the identity assigned on persistence, not a still-pending grant.
            paid=paid with {Items=[paid.Items.Single() with {InstanceId=Guid.NewGuid()}]};
            var proof=new LocalNpcPurchaseProof(new(1,product,1,30,33),Now,0);
            var plan=LocalNpcPurchaseRules.Plan(account,paid,proof,catalog);
            var award=plan.Assets.Items.Single();
            Check.Equal(product,award.Template.TemplateId);Check.Equal(1u,award.Count);
            Check.Equal(0L,plan.Assets.Gold);
            if(product==490706389)Check.Equal(1u,plan.Assets.CashPurchases[LocalNpcPurchaseRules.Counter(product)].Count);
            Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(account,empty,proof,catalog));

        }
        return Task.CompletedTask;
    }
    private static async Task RaidBoxes()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);
        bool strict=ResourcePins.Strict;
        try{ResourcePins.Strict=config.Settings.GetValue("Resources:StrictContentPins",true);catalog.Prepare();}
        finally{ResourcePins.Strict=strict;}
        var f=await QuestCinematicTests.Fixture.Create("raid-tickets");
        await f.Save(f.Account.Selected! with {Level=100});
        await f.Position(38,0,100,100);
        var now=DateTimeOffset.UtcNow;
        ushort seq=100;
        foreach(var (kind,npc,shop,boxes) in new (LocalChannelKind,uint,uint,uint[])[]
        {
            (LocalChannelKind.Fiendwar,619,274,[10306761,490014487,10309055,490014489]),
            (LocalChannelKind.Prey,20478,400000052,[10308561,490014488,10309343,490014490]),
            (LocalChannelKind.Siroco,100000558,100000334,[490018324,10316037,10316917]),
            (LocalChannelKind.Ozma,100000767,100000372,[490021189,490021191])
        })
        foreach(uint id in boxes)
        {
            var offer=catalog.ResolveNpc(f.Account.Selected!,npc,shop,id);
            var cost=offer.Purchase!.Payments.Single();
            var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
                [LocalGiftBoxRules.Grant(cost.Template,cost.Count,now)],new(Gold:offer.UnitPrice));
            using(var seed=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
            {seed.Commit();f.Account=seed.ProposedAccount;f.Assets=seed.ProposedAssets;}
            var executor=new LocalCommerceExecutor(f.Store,catalog,new Items(offer),new FoundationExecutor(),clock:()=>now);
            var context=f.Context();
            var lobby=new CommandContext(f.Account.OwnerGuid,context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(
                typeof(LocalChannelState),new LocalChannelState(kind,true))});
            var buy=LocalCommercePackets.ReadBuy(new PacketWriter().U32(id).U32(1).U32(shop).U32(npc).U8(0).Bytes());
            var effect=await executor.ExecuteAsync(new LocalNpcBuyCommand(seq++,buy.TemplateId,buy.Count,buy.Npc,buy.Shop),lobby,default);
            using var pending=effect.Prepared;
            Check.True(pending!=null&&pending.Commit()==null,$"C21 {id}: {(effect.Outcome as LocalCommerceOutcome)?.Reason}");
            var paid=(LocalCommerceOutcome)pending!.Success.Outcome!;
            f.Account=paid.Account;f.Assets=paid.Assets!;
            Check.Equal(1u,f.Assets.Items.Single(i=>i.Template.TemplateId==id).Count);
            Check.True(!LocalItemRules.All(f.Assets).Any(i=>i.Template.TemplateId==cost.Template.TemplateId));
            Check.Equal(next.Gold-offer.UnitPrice,f.Assets.Gold);
        }
    }
    private static async Task RaidRefund()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);
        bool strict=ResourcePins.Strict;
        try{ResourcePins.Strict=config.Settings.GetValue("Resources:StrictContentPins",true);catalog.Prepare();}
        finally{ResourcePins.Strict=strict;}
        var f=await QuestCinematicTests.Fixture.Create("raid-refund");
        await f.Save(f.Account.Selected! with {Level=100});
        await f.Position(38,0,100,100);
        var now=DateTimeOffset.UtcNow;ushort seq=100;
        var owner=f.Account.Selected!;
        var items=new LocalPvfItemTemplates(provider);
        items.PrepareGm(10316031);
        var stock=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [LocalGiftBoxRules.Grant(items.GetGm(10316031)!,1000,now)],new());
        using(var seed=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,owner,stock,default))
        {seed.Commit();f.Account=seed.ProposedAccount;f.Assets=seed.ProposedAssets;}
        async Task<LocalCommerceOutcome> Order(uint id)
        {
            var executor=new LocalCommerceExecutor(f.Store,catalog,new Items(catalog.ResolveNpc(owner,100000558,100000334,id)),
                new FoundationExecutor(),clock:()=>now);
            var context=f.Context();
            var lobby=new CommandContext(f.Account.OwnerGuid,context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(
                typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Siroco,true))});
            var effect=await executor.ExecuteAsync(new LocalNpcBuyCommand(seq++,id,1,100000558,100000334),lobby,default);
            using var pending=effect.Prepared;
            if(pending is null)return (LocalCommerceOutcome)effect.Outcome!;
            Check.True(pending.Commit()==null);
            var paid=(LocalCommerceOutcome)pending.Success.Outcome!;
            f.Account=paid.Account;f.Assets=paid.Assets!;
            Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
            return paid;
        }
        // 账号每周一次的卡片册、角色终身一次的残香礼盒：退还后可以重新购买。
        foreach(var (box,back) in new (uint,uint)[]{(10316039,10316045),(490021299,490021307)})
        {
            Check.Equal(LocalCommerceStatus.Bought,(await Order(box)).Result);
            Check.Equal(LocalCommerceStatus.Rejected,(await Order(box)).Result);
            var returned=await Order(back);
            Check.Equal(LocalCommerceStatus.Bought,returned.Result);
            Check.Equal(0,returned.ExchangeCounts.Single(x=>x.Product==box).Purchased);
            Check.True(!LocalItemRules.All(f.Assets).Any(i=>i.Template.TemplateId==box));
            Check.Equal(LocalCommerceStatus.Rejected,(await Order(back)).Result);
            Check.Equal(LocalCommerceStatus.Bought,(await Order(box)).Result);
        }
    }
    private static async Task Trading()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);bool strict=ResourcePins.Strict;
        try{ResourcePins.Strict=config.Settings.GetValue("Resources:StrictContentPins",true);catalog.Prepare();}
        finally{ResourcePins.Strict=strict;}
        var f=await QuestCinematicTests.Fixture.Create("npc-trade");
        var c=f.Account.Selected!;var q=c.Gameplay.Quests;
        await f.Save(c with {Level=100,Gameplay=c.Gameplay with {Quests=q with {Cleared=q.Cleared.Add(5936,1).Add(6045,1)}}});
        await f.Position(54,1,863,260);
        var buyer=f.Account.Selected!;
        var gaps=catalog.MerchantGaps.Where(g=>g.Npc==609&&g.Shop==uint.MaxValue).ToArray();
        Check.True(gaps.Length==0,string.Join(", ",gaps.Select(g=>g.Reason)));
        var offer=catalog.ResolveTradingNpc(buyer,609,10158700,1);
        Check.Equal(8332u,offer.UnitPrice);Check.True(offer.Purchase!.Payments.IsEmpty);
        Check.True(offer.Purchase.Limit is {Count:2800,Account:true,Period:LocalCashPurchasePeriod.Daily});
        Check.Throws<InvalidDataException>(()=>catalog.ResolveTradingNpc(buyer,610,10158700,1));
        Check.Throws<InvalidDataException>(()=>catalog.ResolveTradingNpc(buyer,609,10306130,1));

        var now=DateTimeOffset.UtcNow;
        var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:30000000));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,buyer,next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var executor=new LocalCommerceExecutor(f.Store,catalog,new Items(offer),new FoundationExecutor(),clock:()=>now);
        var visible=await executor.ExecuteAsync(new LocalFateExchangeQueryCommand(609,true),f.Context(),default);
        Check.True(visible.Outcome is LocalFateExchangeQueryOutcome {Result:LocalFateExchangeQueryStatus.Projected});
        var hidden=await executor.ExecuteAsync(new LocalFateExchangeQueryCommand(610,true),f.Context(),default);
        Check.True(hidden.Outcome is LocalFateExchangeQueryOutcome {Result:LocalFateExchangeQueryStatus.Rejected});
        var parsed=LocalCommercePackets.ReadBuy(Convert.FromHexString("6C029B0001000000FFFFFFFF6102000001"));
        var request=new LocalNpcBuyCommand(2190,parsed.TemplateId,parsed.Count,parsed.Npc,parsed.Shop){Kind=parsed.Kind};
        long gold=f.Assets.Gold;
        var bought=await Buy(f,executor,request);
        Check.Equal(gold-8332,f.Assets.Gold);
        Check.Equal(1u,bought.Grants.Single().Granted);
        Check.Equal(1,bought.ExchangeCounts.Single(x=>x.Product==10158700).Purchased);
        Check.Equal(10312876u,catalog.ResolveTradingNpc(buyer,609,10158700,2).Purchase!.Payments.Single().Template.TemplateId);
        Check.Equal(10u,catalog.ResolveTradingNpc(buyer,609,10158964,0).Purchase!.Payments.Single().Count);
        Check.Equal(5u,catalog.ResolveTradingNpc(buyer,609,10306130,0).Purchase!.Payments.Single().Count);
        Check.Throws<InvalidDataException>(()=>catalog.ResolveTradingNpc(buyer,609,10158700,0));
        var excess=await executor.ExecuteAsync(request with {Count=2800},f.Context(),default);
        Check.True(excess.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
        await Buy(f,executor,request with {Count=9});
        await Buy(f,executor,request with {Kind=0,Template=10158964});
        Check.Equal(gold-83320,f.Assets.Gold);
        Check.Equal(1u,f.Assets.Items.Single(i=>i.Template.TemplateId==10158964).Count);
        Check.True(!f.Assets.Items.Any(i=>i.Template.TemplateId==10158700));
        foreach(var (shopNpc,shop,box,currency,cost) in new (uint,uint,uint,uint,uint)[]{(619,274,10306761,10158964,3),
            (20478,400000052,490014488,10312876,30),(100000558,100000334,490018324,10312876,30),(100000767,100000372,490021189,10312876,30)})
        {
            var payment=catalog.ResolveNpc(buyer,shopNpc,shop,box).Purchase!.Payments.Single();
            Check.Equal(currency,payment.Template.TemplateId);Check.Equal(cost,payment.Count);
        }
        CommandContext Lobby()
        {
            var context=f.Context();
            return new(f.Account.OwnerGuid,context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalChannelState),
                new LocalChannelState(LocalChannelKind.Siroco,true))});
        }
        var ticket=new LocalNpcBuyCommand(2300,10309055,1,619,274);
        Check.True((await executor.ExecuteAsync(ticket,Lobby(),default)).Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
        await Buy(f,executor,request with {Sequence=2300,Count=10});
        await Buy(f,executor,request with {Sequence=2301,Kind=0,Template=10158964});
        gold=f.Assets.Gold;
        using(var pending=(await executor.ExecuteAsync(ticket with {Sequence=2302},Lobby(),default)).Prepared)
        {
            Check.True(pending is not null&&pending.Commit() is null);
            var entered=(LocalCommerceOutcome)pending!.Success.Outcome!;f.Account=entered.Account;f.Assets=entered.Assets!;
        }
        Check.Equal(gold-10000,f.Assets.Gold);
        Check.Equal(1u,f.Assets.Items.Single(i=>i.Template.TemplateId==10309055).Count);
        Check.True(!f.Assets.Items.Any(i=>i.Template.TemplateId==10158964));
    }
    private static async Task SpecialPurchases()
    {
        static LocalCommerceCatalog Shop(string terms)=>CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            texts["stackable/local.stk"]="[stackable type]\n`[waste]` 0\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n"+terms;
            foreach(int id in new[]{11,12})
            {
                string path=$"stackable/payment-{id}.stk";
                ((Dictionary<long,string>)indices["stackable"])[id]=path;
                texts[path]="[stackable type]\n`[material]` 0\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[stack limit]\n100\n";
            }
        });
        var buyer=TownRouteCatalogTests.Character(100);
        var variable=Shop("[variable need material]\n[material count]\n1\n[materials]\n11 6 12 3\n[/materials]\n[/variable need material]\n");
        Check.True(Offer(variable,buyer).Purchase is {ChooseOneMaterial:true});
        var f=await QuestCinematicTests.Fixture.Create("npc-variable-material");await Seed(f,variable,Now,5);
        await Buy(f,Executor(f,variable,()=>Now),new(35,10,1,1,2));
        uint Left(uint id)=>LocalItemRules.All(f.Assets).Where(x=>x.Template.TemplateId==id).Aggregate(0u,(n,x)=>n+x.Count);
        Check.True(Left(11)==5&&Left(12)==2&&Left(10)==1);
        var request=new LocalNpcPurchaseProof(new(36,10,1,1,2),Now,0);
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(f.Account,f.Assets,request,variable));
        const string refund="[refund purchase item]\n11\n[need material]\n11 1\n[/need material]\n";
        var returned=Shop(refund+Quota(true,"weekly")+Quota(true,"weekly"));
        Check.Equal(1,LocalNpcPurchaseRules.Limits(Offer(returned,buyer).Purchase!).Length);

        var free=Shop("[stack limit]\n1\n[item category]\n`event`\n[/item category]\n");
        Check.True(Offer(free,buyer).Purchase is {FreeEventGrant:true});
        var award=LocalNpcPurchaseRules.Plan(f.Account,f.Assets,request,free);
        Check.Equal(f.Assets.Gold,award.Assets.Gold);
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(f.Account,f.Assets,request with {Request=request.Request with {Count=2}},free));
        Check.Throws<InvalidDataException>(()=>Offer(Shop("[stack limit]\n1\n"),buyer));
    }
    private static async Task ExchangeSubtypes()
    {
        const string disabled="[stackable can not be used]\n";
        static string Source(string type)=>"[stackable type]\n"+type+"\n[attach type]\n`[trade]`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[stack limit]\n100\n";
        static LocalCommerceCatalog Exchange(string product,string material,string marker="")
            =>CommerceTests.FixtureCatalog(change:(texts,indices)=>
            {
                texts["stackable/local.stk"]=Source(product)+"[need material]\n11 2\n[/need material]\n";
                ((Dictionary<long,string>)indices["stackable"])[11]="stackable/cost.stk";
                texts["stackable/cost.stk"]=Source(material)+marker;
            });
        var buyer=TownRouteCatalogTests.Character(100);
        foreach(var (product,material,slot,marker) in new[]{
            ("`[etc]` 1","`[material expert job]` 1",233,""),
            ("`[waste]` 4","`[material]` 3",121,""),
            ("`[waste]` 5","`[waste]` 1",65,""),
            ("`[legacy]` 5","`[upgradable legacy]` 1",65,""),
            ("`[etc]` 1","`[random upgradable legacy]` 1",65,disabled)})
        {
            var rule=Offer(Exchange(product,material,marker),buyer).Purchase!;
            Check.Equal((ushort)65,rule.Product.FirstBagSlot);Check.Equal(100u,rule.Product.StackLimit);
            Check.Equal((ushort)slot,rule.Payments.Single().Template.FirstBagSlot);Check.Equal(2u,rule.Payments.Single().Count);
        }

        var catalog=Exchange("`[etc]` 1","`[material expert job]` 1");
        var f=await QuestCinematicTests.Fixture.Create("npc-exchange-subtypes");await Seed(f,catalog,Now,5);
        await Buy(f,Executor(f,catalog,()=>Now),new(33,10,2,1,2));
        Check.Equal(1u,f.Assets.Items.Single(row=>row.Template.TemplateId==11).Count);
        Check.Equal(2u,f.Assets.Items.Single(row=>row.Template.TemplateId==10).Count);
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(f.Account,f.Assets,new(new(34,10,1,1,2),Now,0),catalog));
    }
    private static Task ShopPages()
    {
        ArchivedShopTests.Verify();
        const string pages="[NPC]\n1\n[type]\n`[etc shop]`\n[hide tab list]\n1\n[show account common inventory item on itemshop]\n12\n[sell info]\n[use category]\n`basic job`\n[tab]\n`flat`\n[item list]\n10 -1 -2 11\n[/item list]\n[/tab]\n[tab]\n`hidden`\n[item list]\n99\n[/item list]\n[/tab]\n[tab]\n`job`\n[category entry]\n[id]\n0\n[item list]\n20\n[/item list]\n[/category entry]\n[category entry]\n[id]\n1\n[item list]\n21\n[/item list]\n[/category entry]\n[/tab]\n[/sell info]\n";
        Check.True(LocalPvfNpcShopCatalog.ParseProducts(pages,0).SetEquals(new long[]{10,11,20}));
        Check.True(LocalPvfNpcShopCatalog.ParseProducts(pages,1).SetEquals(new long[]{10,11,21}));

        return Task.CompletedTask;
    }
    private static async Task GuildPayment()
    {
        LocalCommerceCatalog Guild(string last="quest")=>CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            texts["stackable/local.stk"]+="[need material]\n490011648 3\n[/need material]\n";
            ((Dictionary<long,string>)indices["stackable"])[490011648]="stackable/guild.stk";
            texts["stackable/guild.stk"]="[stackable type]\n`[material]` 0\n[stackable type]\n`["+last+"]` 0\n[attach type]\n`[trade]`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n";
        });
        var catalog=Guild();var f=await QuestCinematicTests.Fixture.Create("npc-guild-payment");await Seed(f,catalog,Now,12);
        var payment=Offer(catalog,f.Account.Selected!).Purchase!.Payments.Single().Template;
        Check.Equal((ushort)177,payment.FirstBagSlot);Check.True(!payment.AccountCommonInventory);
        await Buy(f,Executor(f,catalog,()=>Now),new(20,10,2,1,2));
        var remaining=f.Assets.Items.Single(row=>row.Template.TemplateId==490011648);
        Check.Equal((byte)0,remaining.Location);Check.Equal(6u,remaining.Count);

        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
    }
    private static async Task Payments()
    {
        var catalog=Catalog();var f=await QuestCinematicTests.Fixture.Create("npc-payments");await Seed(f,catalog,Now,12);
        var offer=Offer(catalog,f.Account.Selected!);var proof=new LocalNpcPurchaseProof(new(10,10,2,1,2),Now,0);
        var before=f.Assets;var plan=LocalNpcPurchaseRules.Plan(f.Account,before,proof,catalog);
        Check.Equal(490L,plan.Assets.Gold);Check.Equal(6L,plan.Assets.Items.Where(r=>r.Template.TemplateId==11).Sum(r=>(long)r.Count));
        Check.Equal(8u,plan.Assets.Items.Single(r=>r.Location==45).Count);
        var product=plan.Assets.Items.Single(r=>r.Template.TemplateId==10);
        Check.Equal(2u,product.Count);Check.Equal(Now.AddDays(3).ToUnixTimeSeconds(),product.Attributes.ExpiresAt!.Value);
        Check.Equal(offer.Purchase!.Product,product.Template);Check.Equal(Guid.Empty,product.InstanceId);Check.Equal(119,product.Raw119.Length);
        // A purchase may consume several bag stacks, but not locked, expired or warehouse rows.
        foreach(string invalid in new[]{"missing","locked","expired","warehouse"})
        {
            var rows=before.Items.Select(r=>r.Template.TemplateId!=11?r:invalid switch
            {"missing"=>r with {Count=1},"locked"=>r with {Attributes=r.Attributes with {Locked=true}},
                "expired"=>r with {Attributes=r.Attributes with {ExpiresAt=Now.ToUnixTimeSeconds()}},_=>r with {Location=2,Slot=(ushort)(r.Slot-121)}}).ToImmutableArray();
            Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(f.Account,before with {Items=rows},proof,catalog));
        }
        foreach(var request in new[]{proof.Request with {Count=0},proof.Request with {Count=65536},proof.Request with {Shop=1}})
            Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(f.Account,before,new(request,Now,0),catalog));
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(f.Account,before with {Gold=9},proof,catalog));
        var grant=LocalGiftBoxRules.Grant(offer.Purchase.Product,5,Now);
        var occupied=Enumerable.Range(65,56).Concat(Enumerable.Range(3,6)).Select(slot=>new LocalItemAsset(Guid.NewGuid(),grant.Template,5,0,(ushort)slot,grant.Attributes,grant.Raw119,grant.Detail));
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(f.Account,before with {Items=before.Items.AddRange(occupied)},proof,catalog));
        var bought=await Buy(f,Executor(f,catalog,()=>Now),proof.Request);Check.True(bought.RefreshCommonInventory);
        Check.True(f.Assets.Items.Single(row=>row.Template.TemplateId==10).InstanceId!=Guid.Empty);
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
    }
    private static async Task Quotas()
    {
        foreach(bool accountLimit in new[]{false,true})foreach(var (name,period) in new[]{("daily",LocalCashPurchasePeriod.Daily),("weekly",LocalCashPurchasePeriod.Weekly),("monthly",LocalCashPurchasePeriod.Monthly),("accumulate",LocalCashPurchasePeriod.Lifetime)})
        {
            var catalog=Catalog(Quota(accountLimit,name));var f=await QuestCinematicTests.Fixture.Create($"npc-quota-{accountLimit}-{name}");await Seed(f,catalog,Now);
            var executor=Executor(f,catalog,()=>Now);await Buy(f,executor,new(10,10,2,1,2));
            var limit=Offer(catalog,f.Account.Selected!).Purchase!.Limit!;Check.Equal(period,limit.Period);Check.Equal(accountLimit,limit.Account);
            Check.Equal(2u,LocalNpcPurchaseRules.Window(f.Account.Selected!,f.Assets,10,limit,Now).Used);
            Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(f.Account,f.Assets,new(new(11,10,2,1,2),Now,0),catalog));
            await Buy(f,executor,new(12,10,1,1,2));await f.Reconnect(Guid.NewGuid());
            Check.Equal(3u,LocalNpcPurchaseRules.Window(f.Account.Selected!,f.Assets,10,limit,Now).Used);
            Check.Equal(3L,f.Assets.Items.Where(r=>r.Template.TemplateId==10).Sum(r=>(long)r.Count));
            var other=f.Account.Selected! with {Id=2,Gameplay=f.Account.Selected.Gameplay with {NpcPurchases=ImmutableDictionary<uint,LocalCashPurchaseCount>.Empty}};
            Check.Equal(accountLimit?3u:0u,LocalNpcPurchaseRules.Window(other,f.Assets with {CharacterId=2},10,limit,Now).Used);
            var later=Now.AddMonths(2);Check.Equal(period==LocalCashPurchasePeriod.Lifetime?3u:0u,LocalNpcPurchaseRules.Window(f.Account.Selected!,f.Assets,10,limit,later).Used);
            var counts=LocalNpcPurchaseRules.Counts(f.Account.Selected!,f.Assets,[Offer(catalog,f.Account.Selected!)],Now);
            Check.Equal(accountLimit?(byte)2:(byte)0,counts.Single().Group);Check.Equal(3,counts.Single().Purchased);
            Check.True(accountLimit?f.Account.Selected.Gameplay.NpcPurchases.IsEmpty:!f.Assets.CashPurchases.ContainsKey(LocalNpcPurchaseRules.Counter(10)));
        }
    }
    private static async Task Transactions()
    {
        var now=Now;var catalog=Catalog(Quota(true,"daily"));var f=await QuestCinematicTests.Fixture.Create("npc-transactions");await Seed(f,catalog,now);
        var before=f.Assets;var request=new LocalNpcBuyCommand(11,10,2,1,2);var proof=new LocalNpcPurchaseProof(request,now,0);
        var plan=LocalNpcPurchaseRules.Plan(f.Account,before,proof,catalog);
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(f.Account,before,plan.Character,plan.Assets));
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Validate(f.Account,before,plan.Character,plan.Assets with {Gold=before.Gold},proof,catalog));
        f.Sql("CREATE TRIGGER reject_npc_quota BEFORE INSERT ON local_cash_purchases BEGIN SELECT RAISE(ABORT,'NPC quota rollback'); END");
        var executor=Executor(f,catalog,()=>now);string facts=f.Facts();
        var failed=await executor.ExecuteAsync(request,f.Context(),default);Check.Equal(LocalCommerceStatus.PersistenceFailure,((LocalCommerceOutcome)failed.Outcome!).Result);
        Check.Equal(facts,f.Facts());Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        f.Sql("DROP TRIGGER reject_npc_quota");
        var purchased=await Buy(f,executor,request);var states=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),f.Account).Add(typeof(LocalAssetsSnapshot),f.Assets).Add(typeof(LocalCommerceReplay),purchased.Replay!);
        var replay=await executor.ExecuteAsync(request,new(f.Account.OwnerGuid,new(true,0,null,states)),default);
        Check.Equal(LocalCommerceStatus.Replayed,((LocalCommerceOutcome)replay.Outcome!).Result);Check.True(replay.Prepared is null);
        var oldAccount=f.Account;var oldAssets=f.Assets;await f.Reconnect(Guid.NewGuid());
        var stale=await executor.ExecuteAsync(request with {Sequence=12},new(oldAccount.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),oldAccount).Add(typeof(LocalAssetsSnapshot),oldAssets))),default);
        Check.Equal(LocalCommerceStatus.LeaseLost,((LocalCommerceOutcome)stale.Outcome!).Result);
        now=now.AddDays(1);var boundary=await executor.ExecuteAsync(request with {Sequence=13},f.Context(),default);
        using(var prepared=boundary.Prepared){Check.True(prepared is not null);now=now.AddDays(1);Check.True(prepared!.Commit() is not null);}
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
    }
    private static async Task CombinedQuotas()
    {
        var now=Now;var catalog=Catalog("[purchase limit]\n`character` `daily` 2 `account` `weekly` 3\n[/purchase limit]\n");
        var f=await QuestCinematicTests.Fixture.Create("npc-dual-quota");await Seed(f,catalog,now);
        var rule=Offer(catalog,f.Account.Selected!).Purchase!;Check.Equal(1,rule.AdditionalLimits.Length);
        var executor=Executor(f,catalog,()=>now);await Buy(f,executor,new(10,10,2,1,2));
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(f.Account,f.Assets,new(new(11,10,1,1,2),now,0),catalog));
        Check.Equal(2u,f.Account.Selected!.Gameplay.NpcPurchases[10].Count);Check.Equal(2u,f.Assets.CashPurchases[LocalNpcPurchaseRules.Counter(10)].Count);
        now=now.AddDays(1);await Buy(f,executor,new(12,10,1,1,2));await f.Reconnect(Guid.NewGuid());
        Check.Equal(1u,f.Account.Selected!.Gameplay.NpcPurchases[10].Count);Check.Equal(3u,f.Assets.CashPurchases[LocalNpcPurchaseRules.Counter(10)].Count);
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(f.Account,f.Assets,new(new(13,10,1,1,2),now,0),catalog));
        var counts=LocalNpcPurchaseRules.Counts(f.Account.Selected!,f.Assets,[Offer(catalog,f.Account.Selected!)],now);
        Check.Equal(2,counts.Length);Check.Equal(1,counts.Single(row=>row.Group==0).Purchased);Check.Equal(3,counts.Single(row=>row.Group==2).Purchased);
    }
    private static Task WireAndResources()
    {
        Check.Bytes(Convert.FromHexString("01010000000A00000002000000010000000B00000003000000010000000C00000004000000010000000D00000005000000"),
            LocalFateExchangePackets.NpcCounts707([(3,13,5),(1,11,3),(0,10,2),(2,12,4)]));
        Check.Throws<ProtocolException>(()=>LocalFateExchangePackets.NpcCounts707([(4,10,0)]));
        Check.Throws<ProtocolException>(()=>LocalFateExchangePackets.NpcCounts707([(0,10,-1)]));
        Check.Throws<ProtocolException>(()=>LocalFateExchangePackets.NpcCounts707([(0,10,0),(0,10,1)]));
        var c=TownRouteCatalogTests.Character(100) with {Town=38,Area=0};
        foreach(var (reset,period) in new[]{("",LocalCashPurchasePeriod.Lifetime),("[reset daily purchase item]\n",LocalCashPurchasePeriod.Daily),("[reset monthly purchase item]\n",LocalCashPurchasePeriod.Monthly)})
        {
            var offer=Offer(Catalog("[daily purchase limit]\n`account` 3\n"+reset),c);
            Check.Equal(period,offer.Purchase!.Limit!.Period);Check.True(!offer.Purchase.Limit.Legacy);
        }

        const string material="[stackable type]\n`[material]` 2\n[attach type]\n`[account]`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[stack limit]\n100\n";
        var template=LocalPvfGiftItemTemplates.Parse(812345,false,material,new string('A',64));
        Check.Equal(LocalItemKind.Stackable,template.Kind);Check.Equal((ushort)121,template.FirstBagSlot);Check.Equal(100u,template.StackLimit);

        string common=material.Replace("`[material]` 2","`[material]` 0")+"[stack in account common item inventory]\n";
        var ordinary=LocalPvfItemTemplates.Parse(812345,false,common,new string('A',64));
        Check.True(!ordinary.AccountCommonInventory&&!ordinary.PvfGiftItem);
        Check.Equal((ushort)121,ordinary.FirstBagSlot);Check.Equal((ushort)176,ordinary.LastBagSlot);
        var gift=LocalPvfGiftItemTemplates.Parse(812345,false,common,new string('A',64));
        Check.True(gift.AccountCommonInventory&&gift.PvfGiftItem);

        // Mixed shop roots must not turn repeated unrelated types into specialized use permissions.
        var texts=new Dictionary<string,string>();
        var stackables=new Dictionary<long,string>();
        string[] families=["`[material]` 0","`[dye]` 0","`[upgradable legacy]` 1","`[enchant waste]` 0"];
        for(int i=0;i<families.Length;i++)
        {
            string path="mixed/"+i;stackables[9000+i]=path;
            texts[path]="[stackable type]\n"+families[i]+"\n[stackable type]\n`[quest]` 0\n";
        }
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>{{"stackable",stackables}};
        uint[] roots=[9000,9001,9002,9003];
        var dyes=LocalAvatarDyeCatalog.Parse(texts,indices);Check.Equal(0,dyes.Prepare(roots));
        Check.True(dyes.UnavailableReasons.ContainsKey(9001));Check.True(!dyes.UnavailableReasons.ContainsKey(9000));
        var lottery=new LocalPvfLotteryCatalog(new CommerceResourceTexts(texts,indices));Check.Equal(0,lottery.Prepare(roots));
        Check.True(lottery.Unavailable.ContainsKey(9002));Check.True(!lottery.Unavailable.ContainsKey(9000));
        var craft=LocalEquipmentCraftCatalog.Parse(texts,indices);Check.Equal(0,craft.PrepareEnchant(roots));
        Check.True(roots.All(id=>craft.FindEnchant(id) is null));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        bool saved=ResourcePins.Strict;
        try
        {
            ResourcePins.Strict=config.Settings.GetValue("Resources:StrictContentPins",true);
            return ActualCatalog();
        }
        finally{ResourcePins.Strict=saved;}
    }
    private static Task ActualCatalog()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();
        var items=new LocalPvfItemTemplates(provider);items.RegisterGiftTemplates(catalog.NpcPurchaseTemplates);
        // Match the startup combination: all commerce roots enter both specialized catalogs.
        var random=new LocalPvfRandomBoxCatalog(provider);random.Prepare(catalog.TemplateIds.Prepend(490708133u));items.RegisterGiftTemplates(random.Templates);
        var lucky=new LocalPvfAncientHeroLuckyBoxCatalog(provider);lucky.Prepare(catalog.TemplateIds.Prepend(490708135u));items.RegisterGiftTemplates(lucky.Templates);
        catalog.PrepareGiftBoxes(catalog.TemplateIds,items);
        catalog.PrepareDyes(catalog.TemplateIds.Concat(catalog.GiftTemplateIds),items);
        catalog.PrepareAvatarAbilityChanges(catalog.TemplateIds.Concat(catalog.GiftTemplateIds),items);
        items.Prepare(catalog.TemplateIds);
        catalog.PrepareLottery(catalog.TemplateIds.Concat(catalog.GiftTemplateIds),items);
        var craft=new LocalEquipmentCraftCatalog(provider);craft.Prepare(items.PreparedTemplateIds);
        var carry=new LocalPlayerMailPolicy(provider,items);carry.Prepare(items.PreparedTemplateIds.Append(2682272u));
        Check.Equal(0L,carry.ItemWeight(2682272));
        foreach(var template in catalog.NpcPurchaseTemplates)Check.Equal(template,items.Get(template.TemplateId));
        var c=TownRouteCatalogTests.Character(100,3149) with {Town=38,Area=1};
        foreach(var (id,cost,limit) in new[]{(490709559u,8u,2u),(490708128u,15u,1u)})
        {
            var rule=catalog.ResolveNpc(c,2,15,id).Purchase!;Check.True(rule is not null);Check.Equal(id,rule!.Product.TemplateId);
            Check.Equal(cost,rule.Payments.Single().Count);Check.Equal(490709560u,rule.Payments.Single().Template.TemplateId);
            Check.True(rule.Payments.Single().Template.AccountCommonInventory);Check.Equal(LocalCashPurchasePeriod.Weekly,rule.Limit!.Period);Check.Equal(limit,rule.Limit.Count);
        }
        // Locate real visible placements from this same archive, rather than inventing a town ID.
        var scenes=provider.ReadIndex("town",1048576).Entries.SelectMany(town=>
            System.Text.RegularExpressions.Regex.Matches(provider.ReadText(town.Value,1048576),@"\[area\]\s*(\d+)\s+`")
                .Select(area=>((ushort)town.Key,ushort.Parse(area.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture)))).ToArray();
        foreach(var (npc,shop,id,material,cost) in new[]{(12u,16u,3299u,3300u,10u),(72u,50u,8219u,3314u,1u)})
        {
            LocalNpcOffer? found=null;
            foreach(var (town,area) in scenes)
            {
                var buyer=TownRouteCatalogTests.Character(100,3156,3159,3161,3194) with {Town=town,Area=area};
                try{found=catalog.ResolveNpc(buyer,npc,shop,id);break;}catch(InvalidDataException){ }
            }
            if(found?.Purchase is not {} rule)throw new InvalidDataException($"Actual NPC {npc} shop {shop} product {id} material purchase is unavailable");
            Check.Equal(id,rule.Product.TemplateId);Check.Equal(material,rule.Payments.Single().Template.TemplateId);Check.Equal(cost,rule.Payments.Single().Count);
        }
        return Task.CompletedTask;
    }
}
