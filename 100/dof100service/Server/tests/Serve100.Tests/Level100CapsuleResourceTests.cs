using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Level100CapsuleResourceTests
{
    private const uint CapsuleId=490016725;
    private const string Hash="0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
    private const string Original="[name]\n`Synthetic DPL capsule`\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[trade]`\n[minimum level]\n1\n[maximum level]\n85\n[stackable type]\n`[etc]` 0\n[stack limit]\n1\n[action type]\n`[jumping lv]`\n[/action type]\n[increase status type]\n`[levelUpByTable]` 1 85 100\n[/increase status type]\n[action usable place]\n`[seria room]`\n[/action usable place]\n[expiration date]\n`2030-11-30 06:00:00`\n[display exp up result level]\n1\n[display new area ui]\n0\n";
    private static string Derived=>Original.Replace("[maximum level]\n85","[maximum level]\n99",StringComparison.Ordinal)
        .Replace("[levelUpByTable]` 1 85 100","[levelUpByTable]` 1 99 100",StringComparison.Ordinal)+"[price]\n1\n[value]\n1\n[cool time]\n1000\n";

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Level100 capsule resources bind native193 original85 and derived99 ranges and reject action scene and unknown rules",Definitions);
        yield return("Level100 capsule bounded gift dependency preparation exposes a frozen intact capsule without unrelated archive roots",Dependencies);
    }

    private static Task Definitions()
    {
        foreach(var row in new[]{(Text:Original,Maximum:(byte)85,Cooldown:0u),(Text:Derived,Maximum:(byte)99,Cooldown:1000u)})
        {
            var template=LocalPvfGiftItemTemplates.Parse(CapsuleId,false,row.Text,Hash);
            var parsed=LocalLevel100CapsuleResources.Parse(template,row.Text);
            Check.True(parsed.UnsupportedReason is null);Check.True(ReferenceEquals(template,parsed.Template));
            Check.Equal(193u,parsed.NativeAction);Check.Equal((byte)100,parsed.TargetLevel);Check.Equal(row.Maximum,parsed.MaximumLevel);
            Check.Equal(row.Cooldown,parsed.CooldownMilliseconds);Check.True(parsed.UsablePlaces.SequenceEqual(new[]{"seria room"}));
            Check.True(parsed.Template.PvfGiftItem);Check.Equal(LocalItemKind.Stackable,parsed.Template.Kind);
            Check.Equal((byte)1,parsed.Template.MinimumLevel);Check.Equal(1u,parsed.Template.StackLimit);
            Check.Equal(1922220000L,parsed.Template.ResourceExpiration!.Value);Check.Equal(Hash,parsed.Template.ResourceHash);
        }
        var valid=LocalPvfGiftItemTemplates.Parse(CapsuleId,false,Original,Hash);
        foreach(string invalid in new[]{
            Original.Replace("[jumping lv]","[level up ticket]",StringComparison.Ordinal),
            Original.Replace("[maximum level]\n85","[maximum level]\n99",StringComparison.Ordinal),
            Original.Replace("[maximum level]\n85","[maximum level]\n100",StringComparison.Ordinal),
            Original.Replace("[levelUpByTable]` 1 85 100","[levelUpByTable]` 1 85 99",StringComparison.Ordinal),
            Original.Replace("[levelUpByTable]` 1 85 100","[levelUpByTable]` 2 85 100",StringComparison.Ordinal),
            Original.Replace("[seria room]","[village]",StringComparison.Ordinal),
            Original.Replace("[minimum level]\n1","[minimum level]\n0",StringComparison.Ordinal),
            Original+"[maximum level]\n99\n"})
            Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleResources.Parse(valid,invalid));
        Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleResources.Parse(valid with {TemplateId=490021617},Original));
        Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleResources.Parse(valid with {PvfGiftItem=false},Original));
        var unknown=LocalLevel100CapsuleResources.Parse(valid,Original+"[unverified growth permission]\n1\n");
        Check.True(unknown.UnsupportedReason is not null,"Unknown capsule rule must remain unavailable to the owner");
        return Task.CompletedTask;
    }

    private static Task Dependencies()
    {
        const uint boxId=4_900_001,unrelatedId=4_900_002;
        string box="[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[stackable type]\n`[booster]` 0\n[stack limit]\n100\n[attach type]\n`[trade]`\n[booster info]\n[etc]\n1 490016725 10000 1\n[/etc]\n[/booster info]\n";
        foreach(string text in new[]{Original,Derived})
        {
            var texts=new Dictionary<string,string>{{"stackable/box.stk",box},{"stackable/capsule.stk",text},
                {"stackable/unrelated.stk","[invalid unopened resource]\n"}};
            var index=new Dictionary<long,string>{{boxId,"stackable/box.stk"},{CapsuleId,"stackable/capsule.stk"},{unrelatedId,"stackable/unrelated.stk"}};
            var resources=new CommerceResourceTexts(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>
                {{"stackable",index},{"equipment",new Dictionary<long,string>()}});
            var catalog=new LocalPvfGiftBoxCatalog(resources);catalog.Prepare([boxId]);
            var capsule=catalog.Level100Capsule??throw new InvalidOperationException("Gift dependency did not expose its capsule definition");
            Check.True(capsule.UnsupportedReason is null);Check.Equal(text==Original?(byte)85:(byte)99,capsule.MaximumLevel);
            Check.Equal(2,catalog.Templates.Count);Check.True(!catalog.Templates.ContainsKey(unrelatedId));
            Check.Equal(0,catalog.UnavailableReasons.Count);Check.Equal(0,catalog.Tickets.Count);
            var definition=catalog.Get(boxId)!;var reward=definition.RandomPools.Single().Entries.Single().Reward;
            Check.Equal(CapsuleId,reward.TemplateId);Check.Equal(1u,reward.Count);Check.True(reward.UnavailableReason is null);
            Check.True(ReferenceEquals(capsule.Template,reward.Template));
            catalog.Prepare([boxId,CapsuleId]);Check.True(ReferenceEquals(capsule,catalog.Level100Capsule));
            Check.Equal(2,catalog.Templates.Count);Check.Equal(1,catalog.Definitions.Count());
        }
        return Task.CompletedTask;
    }
}
