using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class ExperienceItemResourceTests
{
    private const string Hash="0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
    private const string Effect="[increase status type]\n`[expUp]` 200000\n[/increase status type]\n";
    private static string Text(string effect=Effect)=>
        "[name]\n`Synthetic direct EXP item`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n"
        +"[attach type]\n`[trade]`\n[stackable type]\n`[etc]` 0\n[item group name]\n`potion`\n[stack limit]\n1000\n"+effect;
    private static LocalItemTemplate Acquire(string text,uint id=9_100_001)=>LocalPvfGiftItemTemplates.Parse(id,false,text,Hash);
    private static LocalExperienceItemDefinition Parse(string text)=>LocalExperienceItemResources.Parse(Acquire(text),text);

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Direct EXP resource fixed percent inclusive table and complete acquisition identity",Definitions);
        yield return("Direct EXP resource purchase metadata event professions and frozen lifetimes",Qualifications);
        yield return("Direct EXP resource rejects unknown effects malformed blocks and unsupported qualifications",RejectedDefinitions);
        yield return("Ancient elf clear potions use PVF permission tags instead of tooltips and item ids",ClearGrowthTags);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Growth pass clear potions actual PVF dungeon debit cold read award and replay",LocalDungeonSettlementTests.GrowthPassDrugs);
        yield return("Ancient elf clear potions actual PVF dungeon debit shared cooldown cold read and replay",LocalDungeonSettlementTests.AncientElfDrugs);
        yield return("Ancient elf clear potions PVF rates duration event stacking restrictions and GM registration",ClearGrowth);
        yield return("Quest growth drug actual PVF registers six templates with original lifetime and rates",QuestGrowth);
        yield return("Direct EXP actual PVF all111 registered templates preserve 80fixed 20percent 11table and qualifications",ActualResources);
    }

    private static Task ClearGrowthTags()
    {
        var text=Text("[exp bonus rate]\n1.25\n[stat change duration]\n600000 `myself`\n"
            +"[explain]\n`该秘药只能在地下城中使用`\n[display category]\n`new`\n")
            .Replace("`[etc]` 0","`[waste]` 0",StringComparison.Ordinal);
        var unrestricted=Parse(text);
        Check.True(unrestricted.UsablePlaces.IsEmpty&&unrestricted.CooldownGroup is null&&unrestricted.Value==125);
        var town=Parse(text+"[action usable place]\n`[village]` `[seria room]`\n[/action usable place]\n"
            +"[cooltime group]\n205\n[cool time]\n10000\n[total usable count]\n5\n[impossible jobs]\n`fighter`\n[/impossible jobs]\n");
        Check.True(town.UsablePlaces.SequenceEqual(["village","seria room"]));
        Check.True(town is {CooldownGroup:205,CooldownMilliseconds:10000,DailyLimit:5,ImpossibleJobs:2});
        var dungeon=Parse(text+"[action usable place]\n`[dungeon]`\n[/action usable place]\n"
            +"[action usable dungeon]\n3 4\n[/action usable dungeon]\n");
        Check.True(dungeon.UsablePlaces.SequenceEqual(["dungeon"])&&dungeon.UsableDungeons.SequenceEqual([3u,4u]));
        Check.Throws<InvalidDataException>(()=>Parse(text+"[stackable can not be used]\n"));
        return Task.CompletedTask;
    }
    private static Task ClearGrowth()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var catalog=new LocalPvfItemTemplates(provider);
        catalog.PrepareGm(7544);
        var normal=catalog.GetExperienceItem(7544)!;
        Check.True(normal.UsablePlaces.IsEmpty&&normal.StackWithEvent);
        Check.True(LocalItemRules.SameBoxSourceTemplate(catalog.GetGm(7544)!,normal.Template));
        catalog.Prepare([7377,7829,2683256,2683271,10005910,10096013,10096014,490002418,490014006,10313921]);
        Check.True(catalog.GetExperienceItem(7377) is {DurationMilliseconds:7200000,Value:100});
        Check.True(catalog.GetExperienceItem(7829) is {StackWithEvent:true,Value:200});
        Check.True(catalog.GetExperienceItem(2683256) is {DurationMilliseconds:660000,Value:11});
        Check.True(catalog.GetExperienceItem(2683271) is {DailyLimit:2,StackWithEvent:false,Value:200});
        Check.True(catalog.GetExperienceItem(10005910) is {DurationMilliseconds:1800000,CooldownMilliseconds:600000,DailyLimit:3});
        foreach(uint id in new uint[]{10096013,10096014})
            Check.True(catalog.GetExperienceItem(id) is {Template.StackLimit:1,Template.RelativeLifetimeSeconds:259200});
        Check.True(catalog.GetExperienceItem(490002418) is {StackWithEvent:false,Value:300});
        Check.True(catalog.GetExperienceItem(490014006) is {MaximumLevel:94});
        Check.True(catalog.GetExperienceItem(10313921) is null); // Town-only, five charges.
        Check.Equal(400u,LocalDungeonClearExperienceRules.WithGrowth(200,0,0,new(7544,2){Bonus=new(normal.Value,normal.StackWithEvent)}));
        Check.Equal(112u,LocalDungeonClearExperienceRules.WithGrowth(101,0,0,new(2683256,1){Bonus=new(11,false)}));
        return Task.CompletedTask;
    }
    private static Task QuestGrowth()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var catalog=new LocalPvfItemTemplates(provider);
        uint[] ids=[10304122,10304435,490017646,490022573,490023086,490023188];
        catalog.Prepare(ids);
        foreach(uint id in ids)
        {
            var d=catalog.GetExperienceItem(id)??throw new InvalidDataException($"Quest growth drug {id} not registered");
            Check.True(d is {Kind:LocalExperienceItemKind.QuestGrowth,CooldownMilliseconds:1800000,CooldownGroup:326});
            Check.Equal(id<490017646?10u:id==490017646?20u:50u,d.Value);
            Check.Equal(id<490017646?(byte)94:(byte)99,d.MaximumLevel);
            Check.Equal(id<=490017646?(byte)1:(byte)0,d.DailyLimit);
            Check.Equal(id is 10304122 or 10304435,d.Template.RelativeLifetimeSeconds>0);
            Check.Equal(id>490017646,d.Template.ResourceExpiration.HasValue);
        }
        return Task.CompletedTask;
    }
    private static Task Definitions()
    {
        var fixedItem=Parse(Text());Check.Equal(LocalExperienceItemKind.Fixed,fixedItem.Kind);Check.Equal(200000u,fixedItem.Value);
        Check.True(fixedItem.Bands.IsEmpty);Check.Equal((byte)1,fixedItem.Template.MinimumLevel);Check.Equal((byte)99,fixedItem.MaximumLevel);
        Check.Equal(ushort.MaxValue,fixedItem.Template.UsableJobs);Check.Equal((ushort)0,fixedItem.ImpossibleJobs);
        Check.True(fixedItem.Template.PvfGiftItem);Check.Equal(Hash,fixedItem.Template.ResourceHash);
        Check.Equal(0u,fixedItem.CooldownMilliseconds);Check.True(fixedItem.CooldownGroup is null);Check.True(fixedItem.UsablePlaces.IsEmpty);
        var percent=Parse(Text(Effect.Replace("[expUp]` 200000","[expUpByPercent]` 3",StringComparison.Ordinal)));
        Check.Equal(LocalExperienceItemKind.Percent,percent.Kind);Check.Equal(3u,percent.Value);Check.True(percent.Bands.IsEmpty);
        var table=Parse(Text(Effect.Replace("[expUp]` 200000","[expUpByTable]` 1 20 104000 21 99 824000",StringComparison.Ordinal)));
        Check.Equal(LocalExperienceItemKind.Table,table.Kind);Check.Equal(0u,table.Value);
        Check.True(table.Bands.SequenceEqual(new[]{new LocalExperienceBand(1,20,104000),new LocalExperienceBand(21,99,824000)}));
        string bounded=Text()+"[maximum level]\n22\n[cool time]\n1000\n[cooltime group]\n0\n"
            +"[action usable place]\n`[village]` `[seria room]` `[dungeon]`\n[/action usable place]\n";
        var qualified=Parse(bounded);Check.Equal((byte)22,qualified.MaximumLevel);Check.Equal(1000u,qualified.CooldownMilliseconds);
        Check.Equal(0u,qualified.CooldownGroup!.Value);Check.True(qualified.UsablePlaces.SequenceEqual(new[]{"village","seria room","dungeon"}));
        var acquired=Acquire(Text());var frozen=new LocalExperienceItemResources();Check.True(frozen.Prepare(acquired,Text()));
        Check.True(ReferenceEquals(acquired,frozen.GetExperienceItem(acquired.TemplateId)!.Template));
        Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(acquired with {PvfGiftItem=false},Text()));
        Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(acquired with {MinimumLevel=2},Text()));
        Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(acquired with {StackLimit=999},Text()));
        Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(acquired with {FirstBagSlot=121},Text()));
        return Task.CompletedTask;
    }

    private static Task Qualifications()
    {
        const string purchase="[need material]\n10315309 20\n[/need material]\n[purchase limit]\n`account` `weekly` 5\n[/purchase limit]\n";
        var ordinary=Parse(Text());var purchased=Parse(Text()+purchase);
        // The native purchase price reader owns these fields; no per-use cost enters this definition.
        Check.Equal(ordinary.Kind,purchased.Kind);Check.Equal(ordinary.Value,purchased.Value);
        Check.Equal(ordinary.Template,purchased.Template);Check.Equal(ordinary.MaximumLevel,purchased.MaximumLevel);
        Check.Equal(ordinary.CooldownMilliseconds,purchased.CooldownMilliseconds);Check.True(purchased.UsablePlaces.IsEmpty);
        foreach(string category in new[]{"","`event`"})
        {
            string metadata="[item category]\n"+category+"\n[/item category]\n"
                +"[impossible contents]\n`hardcore mode` `charac cargo` `ban redeemitem`\n[/impossible contents]\n[display exp up info]\n1\n";
            Check.Equal(200000u,Parse(Text()+metadata).Value);
        }
        string[] jobs=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter",
            "at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"];
        for(int i=0;i<jobs.Length;i++)
        {
            var job=Parse(Text().Replace("`[all]`","`["+jobs[i]+"]`",StringComparison.Ordinal)
                +"[impossible jobs]\n`"+jobs[i]+"`\n[/impossible jobs]\n");
            Check.Equal((ushort)(1<<i),job.Template.UsableJobs);Check.Equal((ushort)(1<<i),job.ImpossibleJobs);
        }
        foreach(string lifetime in new[]{"[expiration date]\n`2030-11-30 06:00:00`\n","[usable period]\n7\n","[daily delete item]\n1\n"})
        {
            string text=Text()+lifetime;var item=Parse(text);var source=item.Template;
            Check.True(source.PvfGiftItem);Check.Equal(200000u,item.Value);
            if(lifetime.StartsWith("[expiration date]",StringComparison.Ordinal))
            {
                // LocalItemTemplate preserves the expiry flag but extends fixed dates to the native ceiling.
                Check.Equal((long)int.MaxValue,source.ResourceExpiration!.Value);
                Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(source with {ResourceExpiration=null},text));
            }
            else if(lifetime.StartsWith("[usable period]",StringComparison.Ordinal))
            {
                Check.Equal(604800u,source.RelativeLifetimeSeconds);
                Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(source with {RelativeLifetimeSeconds=86400},text));
            }
            else
            {
                Check.True(source.DailyDeletion);
                Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(source with {DailyDeletion=false},text));
            }
        }
        return Task.CompletedTask;
    }

    private static Task RejectedDefinitions()
    {
        var acquired=Acquire(Text());
        foreach(string effect in new[]{"[expUp]` 0","[expUp]` -1","[expUp]` 2147483648","[expUp]` 4294967296",
            "[expUp]` 1 2","[expUpByPercent]` 0","[expUpByPercent]` 1 2","[expPercentUp]` 50",
            "[levelUpByTable]` 1 99 100","[expUpByCrackOfDimension]` 1","[petExpUp]` 100",
            "[expUpByTable]` 1 20","[expUpByTable]` 0 20 1","[expUpByTable]` 20 1 1",
            "[expUpByTable]` 1 101 1","[expUpByTable]` 1 20 1 20 99 2","[expUpByTable]` 21 99 1 1 20 2",
            "[expUpByTable]` 1 99 0","[expUpByTable]` 1 99 2147483648"})
            Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(acquired,
                Text(Effect.Replace("[expUp]` 200000",effect,StringComparison.Ordinal))));
        foreach(string invalid in new[]{Text(""),Text()+Effect,Text().Replace("[/increase status type]\n","",StringComparison.Ordinal),
            Text().Replace("[/usable job]\n","",StringComparison.Ordinal),Text()+"[increase status type]\n[/increase status type]\n",
            Text().Replace("[/increase status type]\n","[/increase status type]\n1\n",StringComparison.Ordinal),
            Text()+"[action type]\n`[jumping lv]`\n[/action type]\n",Text()+"[stat change]\n`+` 10 `attack`\n[/stat change]\n",
            Text()+"[unknown use qualification]\n1\n",Text()+"[maximum level]\n0\n",Text()+"[maximum level]\n101\n",
            Text()+"[maximum level]\n99\n[maximum level]\n99\n",Text()+"[display exp up info]\n2\n",
            Text()+"[item category]\n`disible limit dungeon`\n[/item category]\n",
            Text()+"[impossible contents]\n`raid dungeon`\n[/impossible contents]\n",
            Text()+"[impossible jobs]\n`unknown profession`\n[/impossible jobs]\n",
            Text()+"[impossible jobs]\n`mage` `mage`\n[/impossible jobs]\n",
            Text()+"[action usable place]\n`[unknown scene]`\n[/action usable place]\n",
            Text()+"[need material]\n10315309\n[/need material]\n",Text()+"[need material]\n10315309 0\n[/need material]\n",
            Text()+"[need material]\n10315309 20\n",Text()+"[purchase limit]\n`account` `weekly` 0\n[/purchase limit]\n",
            Text()+"[purchase limit]\n`account` `daily` 5\n[/purchase limit]\n",
            Text().Replace("`[etc]` 0","`[etc]` 1",StringComparison.Ordinal)})
        {
            Check.Throws<InvalidDataException>(()=>LocalExperienceItemResources.Parse(acquired,invalid));
            var catalog=new LocalExperienceItemResources();Check.True(!catalog.Prepare(acquired,invalid));
            Check.True(catalog.GetExperienceItem(acquired.TemplateId) is null);
        }
        return Task.CompletedTask;
    }

    // Registered ordinary direct-EXP family in the reviewed 6D379111... PVF, not an ID-based production allowlist.
    private static readonly uint[] ActualIds=
    [
        10012130,10013004,10013005,10013010,10013011,10013012,10013013,10013014,10013015,
        10013017,10013018,10013019,10013020,10013021,10013022,10013023,10013024,10013025,10013026,
        10013027,10013028,10013029,10013030,10013031,10013032,10013033,10013034,10013035,10013036,
        10013037,10013038,10013039,10013040,10013041,10013042,10013043,10013044,10013045,10013046,
        10013047,10013048,10013049,10013050,10013051,10013052,10013053,10013054,10013055,10013056,
        10013057,10013058,10013059,10013060,10013061,10013062,10013063,10013064,10015014,10015134,
        10015199,10095994,10095995,10095996,10147584,10304327,10306593,10313510,10313511,10313605,
        10313706,10314692,10314971,10314972,10314973,10314974,10315098,10315259,10315402,10316244,
        10316245,10316565,10316570,10316571,10317144,10317992,10317993,10318842,10319517,10319770,
        10319771,490707265,2683276,690001552,690001553,690001554,2749682,10002954,10004614,10004615,
        10004673,10004674,10005054,10005055,10005056,10005057,2749909,10002910,8480,10006059,10320728,10321157
    ];

    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var index=provider.ReadIndex("stackable",1024*1024);var catalog=new LocalExperienceItemResources();
        var definitions=new Dictionary<uint,LocalExperienceItemDefinition>();var texts=new Dictionary<uint,string>();
        Check.Equal(111,ActualIds.Length);Check.Equal(111,ActualIds.Distinct().Count());
        foreach(uint id in ActualIds)
        {
            string path=index.Entries[id],text=provider.ReadText(path,1024*1024),hash=provider.Probe(path).Sha256;
            var template=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
            Check.True(catalog.Prepare(template,text),"Direct EXP template did not prepare: "+id);
            var item=catalog.GetExperienceItem(id)??throw new InvalidDataException("Missing prepared EXP template: "+id);
            Check.True(ReferenceEquals(template,item.Template));Check.Equal(hash,item.Template.ResourceHash);
            Check.True(item.Template.PvfGiftItem);Check.Equal(LocalItemKind.Stackable,item.Template.Kind);
            Check.True(item.UsablePlaces.IsEmpty);Check.Equal(0u,item.CooldownMilliseconds);Check.True(item.CooldownGroup is null);
            definitions.Add(id,item);texts.Add(id,text);
        }
        Check.Equal(80,definitions.Values.Count(d=>d.Kind==LocalExperienceItemKind.Fixed));
        Check.Equal(20,definitions.Values.Count(d=>d.Kind==LocalExperienceItemKind.Percent));
        Check.Equal(11,definitions.Values.Count(d=>d.Kind==LocalExperienceItemKind.Table));
        Check.Equal(22,definitions.Values.Count(d=>d.Template.ResourceExpiration is not null));
        Check.Equal(13,definitions.Values.Count(d=>d.Template.RelativeLifetimeSeconds!=0));
        Check.Equal(5,definitions.Values.Count(d=>d.Template.DailyDeletion));
        Check.Equal(6,texts.Values.Count(t=>t.Replace("\r","").Contains("\n[need material]\n",StringComparison.Ordinal)));
        Check.Equal(5,texts.Values.Count(t=>t.Replace("\r","").Contains("\n[purchase limit]\n",StringComparison.Ordinal)));
        Check.Equal(200000u,definitions[10012130].Value);Check.Equal((byte)20,definitions[10012130].Template.MinimumLevel);
        Check.Equal((ushort)(1<<11),definitions[10012130].ImpossibleJobs);
        Check.Equal(1,definitions.Values.Count(d=>d.ImpossibleJobs!=0));
        Check.Equal((ushort)(1<<1),definitions[10316571].Template.UsableJobs);
        Check.Equal((ushort)(1<<8),definitions[10319771].Template.UsableJobs);
        Check.Equal((ushort)(1<<3),definitions[490707265].Template.UsableJobs);
        Check.Equal(3,definitions.Values.Count(d=>d.Template.UsableJobs!=ushort.MaxValue));
        Check.Equal(3u,definitions[10313510].Value);Check.Equal((byte)96,definitions[10313510].Template.MinimumLevel);
        Check.Equal((byte)99,definitions[10313510].MaximumLevel);Check.Equal(4u,definitions[10313511].Value);
        Check.Equal(50u,definitions[10095994].Value);Check.Equal((byte)20,definitions[10095994].Template.MinimumLevel);
        Check.Equal((byte)22,definitions[10095994].MaximumLevel);Check.Equal(432000u,definitions[10095994].Template.RelativeLifetimeSeconds);
        Check.True(definitions[10315402].Bands.SequenceEqual(new[]{new LocalExperienceBand(1,16,103300),
            new LocalExperienceBand(17,45,1400000),new LocalExperienceBand(46,54,5030000),new LocalExperienceBand(55,84,11910000),
            new LocalExperienceBand(85,88,94500000),new LocalExperienceBand(89,93,117800000),new LocalExperienceBand(94,99,119750000)}));
        Check.Equal((long)int.MaxValue,definitions[10315402].Template.ResourceExpiration!.Value);
        Check.True(definitions[10147584].Template.DailyDeletion);Check.True(definitions[690001552].Template.DailyDeletion);
        var gifts=new LocalPvfGiftBoxCatalog(provider);gifts.Prepare(ActualIds);
        Check.Equal(111,gifts.Templates.Count);Check.Equal(0,gifts.UnavailableReasons.Count);
        var items=new LocalPvfItemTemplates(provider);items.RegisterGiftTemplates(gifts.Templates.Values);
        foreach(uint id in ActualIds)
        {
            var registered=items.GetExperienceItem(id)??throw new InvalidDataException("EXP use owner omitted acquired template: "+id);
            Check.Equal(definitions[id].Template,registered.Template);Check.Equal(definitions[id].Kind,registered.Kind);
            Check.Equal(definitions[id].Value,registered.Value);Check.True(definitions[id].Bands.SequenceEqual(registered.Bands));
        }
        return Task.CompletedTask;
    }
}
