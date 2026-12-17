using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class SupportGiftResourceTests
{
    private static readonly DateTimeOffset Now=DateTimeOffset.FromUnixTimeSeconds(1800000000);

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Adventure support welcome event and incomplete gift resources",Resources);
        yield return("Adventure support gifts use C160 and reject expired or selected rewards",Open);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Adventure support PVF welcome boxes grant title, pet, contracts and ordinary rewards",Actual);
    }

    internal static LocalCommerceCatalog Fixture(string? change=null)
    {
        var commerce=CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            void Add(uint id,string text)
            {
                string path=$"stackable/support-welcome-{id}.stk";
                texts[path]=text;
                ((Dictionary<long,string>)indices["stackable"])[id]=path;
            }
            const string header="[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n"
                +"[stackable type]\n`[booster]` 0\n[stack limit]\n1\n[usable period]\n7\n[booster info]\n";
            const string pool="[stackable]\n1 810062 1000 1\n[/stackable]\n";
            Add(SupportGiftTests.Ticket,SupportGiftTests.Definition(SupportGiftTests.Ticket));
            Add(490017645,header+string.Concat(Enumerable.Repeat(pool,11))+"[/booster info]\n");
            string second=header+pool+pool+"[/booster info]\n";
            if(change!="missing")Add(490017641,change switch
            {
                "duration"=>second.Replace("period]\n7","period]\n14"),
                "unresolved"=>second.Replace("810062","810099"),
                "truncated"=>second.Replace(pool+pool,pool),
                _=>second
            });
        });
        commerce.PrepareGiftBoxes(LocalSupportGiftCatalog.TemplateIds);
        return commerce;
    }

    private static Task Resources()
    {
        const string definition="[return user welcome reward reset]\n0\n[welcome reward]\n490017645 1 490017641 1\n"
            +"[benefit period]\n2419200\n[mission]\n[reward]\n123 1\n[/mission]\n";
        LocalSupportGiftCatalog.ValidateEvent(definition);
        foreach(string invalid in new[]{definition.Replace("2419200","604800"),definition.Replace("reset]\n0","reset]\n1"),
            definition.Replace("490017645 1","490017645 2"),definition.Replace("490017641","490017645"),
            definition+"[welcome reward]\n490017645 1 490017641 1\n"})
            Check.Throws<InvalidDataException>(()=>LocalSupportGiftCatalog.ValidateEvent(invalid));
        foreach(string change in new[]{"missing","duration","unresolved","truncated"})
            Check.Throws<InvalidDataException>(()=>LocalSupportGiftCatalog.FromPrepared(Fixture(change)));
        return Task.CompletedTask;
    }

    private static async Task<LocalGmGameTests.Fixture> Grant(ImmutableArray<LocalItemTemplate> gifts)
    {
        var f=await LocalGmGameTests.New("support-welcome");
        var grants=gifts.Select(t=>LocalGiftBoxRules.Grant(t,1,Now)).ToImmutableArray();
        await f.Save(f.Account.Selected!,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants,new(),preferQuickSlots:false));
        foreach(var template in gifts)
        {
            var row=f.Assets.Items.Single(x=>x.Template.TemplateId==template.TemplateId);
            Check.Equal(1u,row.Count);
            Check.Equal(Now.AddDays(7).ToUnixTimeSeconds(),row.Attributes.ExpiresAt!.Value);
            Check.Equal(row.Attributes.ExpiresAt.Value,(long)BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan()[56..]));
        }
        return f;
    }

    private static LocalCashPackageOpenCommand Request(LocalGmGameTests.Fixture f,uint id,ushort seq)
        =>new(seq,f.Assets.Items.Single(x=>x.Template.TemplateId==id).Slot){RequestOpcode=160,RandomRequest=true};

    private static async Task Open()
    {
        var commerce=Fixture();
        var f=await Grant(LocalSupportGiftCatalog.FromPrepared(commerce));
        var before=f.Assets;
        var now=Now.AddDays(7);
        var executor=new LocalCommerceExecutor(f.Store,commerce,new SupportGiftTests.Items(),new FoundationExecutor(),clock:()=>now);
        async Task<LocalCommerceOutcome> Send(LocalCashPackageOpenCommand cmd)
            =>(LocalCommerceOutcome)f.Apply(await executor.ExecuteAsync(cmd,f.Context,default)).Outcome!;
        var request=Request(f,490017641,1);
        Check.Equal(LocalCommerceStatus.Rejected,(await Send(request)).Result);
        now=Now;
        Check.Equal(LocalCommerceStatus.Rejected,(await Send(request with {Selections=[new(810062,0)]})).Result);
        Check.Equal(LocalCommerceStatus.Rejected,(await Send(request with {RequestOpcode=510,RandomRequest=false})).Result);
        await f.ColdUnchanged(before);
        var opened=await Send(request);
        Check.True(opened.Result==LocalCommerceStatus.PackageOpened,opened.Reason??opened.Status);
        Check.Equal(2u,f.Assets.Items.Single(x=>x.Template.TemplateId==SupportGiftTests.Ticket).Count);
        Check.True(f.Assets.Items.All(x=>x.Template.TemplateId!=490017641));
        Check.Equal(1u,f.Assets.Items.Single(x=>x.Template.TemplateId==490017645).Count);
        await f.ColdUnchanged(f.Assets);
    }

    private static async Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var commerce=new LocalCommerceCatalog(provider);
        var items=new LocalPvfItemTemplates(provider);
        commerce.PrepareGiftBoxes(LocalSupportGiftCatalog.TemplateIds,items);
        var gifts=LocalSupportGiftCatalog.FromPrepared(commerce);
        Check.True(gifts.SequenceEqual(LocalSupportGiftCatalog.Load(provider)));
        var f=await Grant(gifts);
        var executor=new LocalCommerceExecutor(f.Store,commerce,items,new FoundationExecutor(),clock:()=>Now);
        ushort seq=0;
        async Task OpenBox(uint id,params (uint Item,uint Count)[] expected)
        {
            var effect=await executor.ExecuteAsync(Request(f,id,++seq),f.Context,default);
            var opened=(LocalCommerceOutcome)f.Apply(effect).Outcome!;
            Check.True(opened.Result==LocalCommerceStatus.PackageOpened,opened.Reason??opened.Status);
            Check.True(opened.GiftRewards.Select(r=>(r.TemplateId,r.Count)).SequenceEqual(expected));
            Check.True(f.Assets.Items.All(x=>x.Template.TemplateId!=id));
        }
        await OpenBox(490017645,(400330302,1),(400990526,1),(10312874,200),(490017647,1),(10000844,10),
            (490013875,1),(490013873,1),(43,14),(30,14),(10000391,14),(2660703,14));
        var title=f.Assets.Items.Single(r=>r.Template.TemplateId==400330302);
        var pet=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(r=>r.Template.TemplateId==400990526);
        Check.True(pet.Pet is {NativeSerial:>0});
        Check.Equal(Now.AddDays(30).ToUnixTimeSeconds(),title.Attributes.ExpiresAt!.Value);
        Check.Equal(title.Attributes.ExpiresAt.Value,pet.Attributes.ExpiresAt!.Value);
        foreach(byte type in new[]{LocalPremiumRules.Conqueror,LocalPremiumRules.SkillMaster,LocalPremiumRules.Crystal,LocalPremiumRules.Growth})
            Check.Equal(Now.AddDays(14).ToUnixTimeSeconds(),LocalPremiumRules.Deadline(f.Assets.Premium,type));
        Check.True(f.Assets.Items.All(r=>r.Template.TemplateId is not (43 or 30 or 10000391 or 2660703)));
        await OpenBox(490017641,(490017642,1),(2660671,20));
        foreach(var (id,count) in new (uint,uint)[]{(10312874,200),(490017647,1),(10000844,10),(490013875,1),(490013873,1),(490017642,1),(2660671,20)})
            Check.Equal(count,f.Assets.Items.Single(r=>r.Template.TemplateId==id).Count);
        await f.ColdUnchanged(f.Assets);
    }
}
