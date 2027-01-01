using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class BladeFestivalTests
{
    private static PvfResourceProvider Open()=>new(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
        Path.Combine(Program.ExternalFixtures,"Client100Profile.json"),stableSource:true);

    public static Task Resources()
    {
        using var pvf=Open();
        var items=new LocalPvfItemTemplates(pvf);
        var drops=new LocalDungeonDropCatalog(pvf,items);
        var dungeons=new LocalDungeonCatalog(pvf);
        var rng=new Random(83);
        for(uint first=400001401;first<400001551;first+=10)
        {
            uint[] eighth=[];
            for(uint i=0;i<10;i++)
            {
                var stage=dungeons.BladeArea(first+i);
                var pool=stage.BladeEquipment;
                Check.True(!pool.IsDefaultOrEmpty&&pool.All(LocalBladeEquipment.Contains)&&!stage.DisableDrops,$"Stage {first+i}");
                if(i==7)eighth=pool.ToArray();
                if(i>=8)Check.True(pool.SequenceEqual(eighth));
                var boss=new LocalDungeonMonster(109012513,20,3);
                var gear=LocalBladeEquipment.Roll(pool,boss,drops,rng);
                Check.True(gear?.Template is {} t&&pool.Contains(t.TemplateId)&&gear.QualitySeed>0);
                LocalDungeonDropRules.ValidateReward(gear!);
                Check.True(LocalBladeEquipment.Roll(pool,boss with {Dummy=true},drops,rng)==null);
            }
        }
        var catalog=new LocalCommerceCatalog(pvf);
        var texts=new CommerceResourceTexts(pvf);
        var shelves=catalog.BladeMerchantScripts().ToArray();
        Check.True(shelves.Select(s=>s.Shop).SequenceEqual(new uint[]{100000381,100000382,100000383}));
        uint[] stock=[490022711,490022754,490022723,490022953,490022955,490022740,490022724,490022714,
            490022713,490022741,490022742,490022722,490022750,490022743,490022744,490022732,490022735];
        foreach(var (npc,shop,path,script) in shelves)
        {
            var products=LocalPvfNpcShopCatalog.AllProducts(script,texts).ToHashSet();
            Check.True(products.SetEquals(stock),$"{npc} {shop} {path}");
            foreach(uint product in stock)
            {
                var rule=catalog.ReadNpcPurchase(product,new()).Purchase!;
                var price=rule.Payments.Single();
                Check.Equal(LocalBladeEquipment.Badge,price.Template.TemplateId);
                if(product==490022754)Check.True(price.Count==250&&rule.Limit is {Count:1,Period:LocalCashPurchasePeriod.Weekly});
                if(product==490022711)Check.True(price.Count==500&&rule.Limit is {Count:3,Period:LocalCashPurchasePeriod.Lifetime});
                if(product==490022735)Check.True(price.Count==1&&rule.Limit==null);
            }
        }
        return Task.CompletedTask;
    }

    public static async Task Rewards()
    {
        using var pvf=Open();
        var items=new LocalPvfItemTemplates(pvf);
        foreach(uint id in LocalBladeFestivalRules.RewardTemplates.Append(400060336u))
        {
            items.PrepareGm(id);
            Check.True(items.Get(id)?.TemplateId==id,"Missing Blade template "+id);
        }
        var templates=new LocalEntryTests.SyntheticTemplates();
        var catalog=CommerceTests.FixtureCatalog();
        await using var f=await ActivityFixture.New("blade-rewards",(store,inner,clock)=>
            new LocalBladeFestivalExecutor(store,items,new LocalCommerceExecutor(store,catalog,items,inner),clock.GetUtcNow));
        var profile=f.Account.Selected!.Gameplay;
        var blade=templates.Get(0)! with {Job=11,Gameplay=profile with {Progression=profile.Progression with {GrowType=0x15}}};
        var account=f.Account;
        using(var list=await f.Store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
        {list.Commit();account=list.Proposed;}
        using(var create=await f.Store.PrepareCreateAsync(account,"EventBlade",blade,1,default))
        {create.Commit();account=create.Proposed;}
        using(var select=await f.Store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[1]},false,default))
        {select.Commit();account=select.Proposed;}
        await f.Reseed(account);
        async Task Request(LocalBladeFestivalAction action,int id=0,string expected="Changed")
        {
            var result=await f.Session.SubmitAsync(new LocalBladeFestivalCommand(action,id));
            var outcome=(LocalBladeFestivalOutcome)result.Outcome!;
            Check.True(outcome.Status==expected,outcome.Reason??outcome.Status);
        }
        await Request(LocalBladeFestivalAction.Register,1);
        Check.True(f.Session.Snapshot.Get<LocalBladeRegistration>()!.Active(f.Account));
        for(int day=2;day<=6;day++)
        {
            f.Time.Now=f.Time.Now.AddDays(1);
            await Request(LocalBladeFestivalAction.Visit);
            if(day%3!=0)continue;
            await Request(LocalBladeFestivalAction.Claim);
            await Request(LocalBladeFestivalAction.Claim,0,"Invalid");
            var mail=f.Account.Selected!.Gameplay.Mailbox.Mails.Select(m=>m.Attachments.Single().Asset).ToArray();
            Check.Equal(day==3?2:5,mail.Length);
            Check.Equal(day==3?80L:90L,mail.Where(a=>a.Template.TemplateId==LocalBladeEquipment.Badge).Sum(a=>(long)a.Count));
            if(day==6)Check.True(mail.Any(a=>a.Template.TemplateId==490022732)&&mail.Any(a=>a.Template.TemplateId==490022737));
        }
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,Enumerable.Range(1,8)
            .Select(i=>LocalGiftBoxRules.Grant(items.Get(400060336)!,1,f.Time.Now,(uint)i)).ToArray());
        using(var add=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {add.Commit();account=add.ProposedAccount;}
        await f.Reseed(account);
        var request=new LocalDisassembleCommand(100,0,ushort.MaxValue,0,
            [..f.Assets.Items.Where(a=>a.Template.TemplateId==400060336).Select(a=>a.Slot)]){Shortcut=Guid.NewGuid()};
        var plan=LocalEquipmentDisassemblyRules.Plan(f.Account,f.Assets,request,catalog,items,17);
        Check.Equal(8,plan.BladeCount);
        using(var write=await f.Store.PrepareEquipmentDisassemblyAsync(f.Account,f.Assets,plan,default))
        {write.Commit();account=write.ProposedAccount;}
        await f.Reseed(account);
        Check.Equal(8u,f.Assets.Items.Single(a=>a.Template.TemplateId==LocalBladeEquipment.Badge).Count);
        var book=(await f.Store.ReadBladeBookAsync(account,default)).Book;
        Check.True(book.Progress[6]==8&&book.Experience==500&&!book.Progress.ContainsKey(5));
        await Request(LocalBladeFestivalAction.Claim,6);
        await Request(LocalBladeFestivalAction.Claim,6,"Invalid");
        Check.Equal(570,(await f.Store.ReadBladeBookAsync(f.Account,default)).Book.Experience);
    }
}
