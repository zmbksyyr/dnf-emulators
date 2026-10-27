using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class EquipmentEnchantResourceTests
{
    private static readonly string Hash=new('A',64),CardHash=new('B',64);
    private const string Bead="[name]\n`Synthetic shoe bead`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[stackable type]\n`[enchant waste]` 0\n[monster card id]\n7002\n[/monster card id]\n";
    private const string Card="[name]\n`Synthetic card`\n[stackable type]\n`[material expert job]` 1\n[item category]\n`monster card`\n[/item category]\n[string data]\n`synthetic.img` `[shoes]` `[waist]`\n[/string data]\n[enchant table]\n[enchant index]\n0\n[stuck resistance]\n3\n[/enchant index]\n[enchant index]\n2\n[stuck resistance]\n5\n[/enchant index]\n[/enchant table]\n";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Equipment enchant bead resolves card identity, permitted types, upgrades and target intersections",Definition);
        yield return ("Equipment enchant bead resolves missing templates on demand and accepts expiring beads",OnDemand);
        yield return ("Equipment enchant resources reject ambiguous identities, unsupported use rules and malformed card tables",Reject);
        yield return ("Equipment craft material subtype1 admission and bead account-after-trade metadata stay explicit",Templates);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return ("Equipment enchant actual100 shoe and waist beads resolve their monster cards",ActualResources);}
    private static Task Definition()
    {
        var definition=LocalEquipmentCraftCatalog.ParseEnchant(7001,Bead+"[target item id]\n8001 8002\n[/target item id]\n[bead limited usable item]\n8002\n[/bead limited usable item]\n",Hash,Card,CardHash);
        Check.Equal(7001U,definition.BeadTemplateId);Check.Equal(7002U,definition.CardTemplateId);
        Check.Equal(Hash,definition.ResourceHash);Check.Equal(CardHash,definition.CardResourceHash);
        Check.True(definition.EquipmentTypes.SequenceEqual(new[]{"[shoes]","[waist]"}));
        Check.True(definition.UpgradeLevels.SequenceEqual(new byte[]{0,2}));
        Check.True(definition.TargetTemplateIds.SequenceEqual(new uint[]{8001,8002}));
        Check.True(definition.LimitedTemplateIds.SequenceEqual(new uint[]{8002}));
        var fallback=LocalEquipmentCraftCatalog.ParseEnchant(7001,Bead.Replace("[monster card id]","[enchant index]").Replace("[/monster card id]","[/enchant index]"),Hash,Card[..Card.IndexOf("[enchant table]",StringComparison.Ordinal)],CardHash);
        Check.Equal(7002U,fallback.CardTemplateId);Check.True(fallback.UpgradeLevels.SequenceEqual(new byte[]{0}));
        return Task.CompletedTask;
    }
    private static Task OnDemand()
    {
        // A bead granted after startup (mail/drop) must resolve without a second Prepare.
        var texts=new Dictionary<string,string>{{"stackable/7001.stk",Bead},{"stackable/7002.stk",Card}};
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>
        {
            ["stackable"]=new Dictionary<long,string>{{7001,"stackable/7001.stk"},{7002,"stackable/7002.stk"}}
        };
        var catalog=LocalEquipmentCraftCatalog.Parse(texts,indices);
        var resolved=catalog.FindEnchant(7001)??throw new InvalidDataException("On-demand bead missing");
        Check.Equal(7002U,resolved.CardTemplateId);Check.True(catalog.FindEnchant(9999) is null);
        var expiring=LocalEquipmentCraftCatalog.ParseEnchant(7001,Bead+"[expiration date]\n2030-12-09 06:00:00\n",Hash,Card,CardHash);
        Check.Equal(7002U,expiring.CardTemplateId);return Task.CompletedTask;
    }
    private static Task Reject()
    {
        foreach(string bead in new[]{Bead.Replace("7002","7002 7003"),Bead.Replace("7002","0"),
            Bead+"[enchant index]\n7003\n",Bead.Replace("`[all]`","`[swordman]`"),Bead.Replace("\n1\n","\n50\n"),
            Bead+"[maximum level]\n99\n",Bead+"[target item id]\n0\n",Bead+"[target item id]\n8001 8001\n",
            Bead+"[variable need material]\n3227 5\n",Bead+"[action type]\n`[add fatigue]` 10\n"})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseEnchant(7001,bead,Hash,Card,CardHash));
        foreach(string card in new[]{Card.Replace("`[shoes]` `[waist]`","`[creature]`"),Card.Replace("`[shoes]` `[waist]`","`[shoes]` junk"),
            Card.Replace("`monster card`","`material`"),Card.Replace("[material expert job]","[material]"),
            Card.Replace("[enchant index]\n2","[enchant index]\n0"),Card.Replace("[enchant index]\n2","[enchant index]\n256"),
            Card.Replace("[/enchant table]",string.Empty),Card.Replace("[enchant table]","[enchant table]\n[enchant table]"),
            Card.Replace("[enchant index]\n2","[enchant index]\n-1")})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseEnchant(7001,Bead,Hash,card,CardHash));
        return Task.CompletedTask;
    }
    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var catalog=new LocalEquipmentCraftCatalog(provider);catalog.Prepare([18000U,2600313U,2600315U,3619U]);
        var templates=new LocalPvfItemTemplates(provider);templates.Prepare([18000U,2600313U,3242U,10313057U]);
        Check.True(templates.Get(3242) is {Kind:LocalItemKind.Stackable,FirstBagSlot:121});
        Check.True(templates.Get(10313057) is {Kind:LocalItemKind.Stackable,FirstBagSlot:121});
        Check.True(templates.Get(2600313) is {PvfGiftItem:true,AccountAfterFirstTrade:true,StackLimit:1000,FirstBagSlot:65});
        var equipment=catalog.FindEquipment(18000)??throw new InvalidDataException("Actual level-one shoe missing");
        Check.Equal("[shoes]",equipment.EquipmentType);Check.Equal(1,equipment.MinimumLevel);Check.Equal((short)17,equipment.TargetEquipmentSlot);
        var shoe=catalog.FindEnchant(2600313)??throw new InvalidDataException("Actual shoe bead missing");
        Check.Equal(3619U,shoe.CardTemplateId);Check.True(shoe.EquipmentTypes.SequenceEqual(new[]{"[shoes]"}));
        Check.True(shoe.UpgradeLevels.SequenceEqual(new byte[]{0,1,2}));
        var waist=catalog.FindEnchant(2600315)??throw new InvalidDataException("Actual waist bead missing");
        Check.Equal(3621U,waist.CardTemplateId);Check.True(waist.EquipmentTypes.SequenceEqual(new[]{"[waist]"}));
        Check.True(catalog.FindEnchant(3619) is null);return Task.CompletedTask;
    }
    private static Task Templates()
    {
        const string material="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[free]`\n[item group name]\n`stuff etc`\n[stackable type]\n`[material]` 1\n";
        foreach(uint id in new uint[]{3242,10313057})
        {
            string definition=id==3242?material:material.Replace("[free]","[trade]").Replace("stuff etc","mineral stuff");
            Check.True(LocalPvfItemTemplates.Parse(id,false,definition,Hash) is {Kind:LocalItemKind.Stackable,FirstBagSlot:121,AccountAfterFirstTrade:false});
            foreach(string bad in new[]{definition.Replace(id==3242?"[free]":"[trade]","[account]"),definition.Replace(id==3242?"stuff etc":"mineral stuff","another group"),definition.Replace("\n1\n","\n2\n")})
                Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(id,false,bad,Hash));
        }
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(9999,false,material,Hash));
        string bead=Bead+"[trade limit]\n1 `[account]`\n[stack limit]\n1000\n";
        var template=LocalPvfItemTemplates.Parse(7001,false,bead,Hash);
        Check.True(template is {PvfGiftItem:true,AccountAfterFirstTrade:true,StackLimit:1000,FirstBagSlot:65});
        Check.Equal(template,LocalPvfGiftItemTemplates.Parse(7001,false,bead,Hash));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(7001,false,bead.Replace("1 `[account]`","2 `[account]`"),Hash));
        return Task.CompletedTask;
    }
}
