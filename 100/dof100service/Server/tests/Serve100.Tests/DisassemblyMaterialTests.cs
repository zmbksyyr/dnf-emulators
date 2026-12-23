using Microsoft.Extensions.Configuration;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class DisassemblyMaterialTests
{
    internal const string Definition="[minimum level]\n1\n[usable job]\n`[all]`\n[attach type]\n`[free]`\n[stackable type]\n`[material]` 1\n[item group name]\n`element stuff`\n";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Disassembly element crystals accept pinned material subtype and reject mismatched permissions",Shapes);
        yield return("Disassembly resolves late GM mail equipment with the same PVF rules as startup",LateEquipment);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Disassembly actual PVF sealed bracelet and katana prepare every reward template",ActualResources);}
    private static Task Shapes()
    {
        foreach(uint id in new uint[]{3166,3167})
        {
            var template=LocalPvfItemTemplates.Parse(id,false,Definition,new string('A',64));
            Check.Equal(LocalItemKind.Stackable,template.Kind);Check.Equal((ushort)121,template.FirstBagSlot);
            Check.Equal((ushort)176,template.LastBagSlot);Check.True(!LocalSharedMaterialRules.TrySlot(id,out _));
            foreach(string invalid in new[]{Definition.Replace("[material]` 1","[material]` 0"),
                Definition.Replace("[material]` 1","[waste]` 1"),Definition.Replace("[free]","[account]"),
                Definition.Replace("[all]","[swordman]"),Definition.Replace("element stuff","cube stuff"),
                Definition.Replace("[minimum level]\n1","[minimum level]\n2"),Definition+"[expiry]\n1\n"})
                Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(id,false,invalid,new string('A',64)));
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(id,true,Definition,new string('A',64)));
        }
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(9999,false,Definition,new string('A',64)));
        return Task.CompletedTask;
    }
    private static Task LateEquipment()
    {
        var catalog=CommerceTests.FixtureCatalog(equipment:true,change:(texts,indices)=>
        {
            var equipment=(Dictionary<long,string>)indices["equipment"];
            foreach(var (id,suffix) in new[]{(100050921,""),(21,"[cannot disjoint]\n1\n"),(22,"[not for sale]\n1\n")})
            {
                string path=$"equipment/{id}.equ";
                equipment[id]=path;
                texts[path]="[minimum level]\n100\n[rarity]\n4\n[value]\n84800\n"+suffix;
            }
            texts["equipment/100050921.equ"]+="[repair price]\n30\n[grade]\n10\n[durability]\n45\n";
            texts["equipment/pricetable.tbl"]+="[repair cost]\n0.5\n";
            var stackable=(Dictionary<long,string>)indices["stackable"];
            stackable[10158124]="stackable/soul.stk";
            texts["stackable/soul.stk"]="[stackable type]\n`[material]` 0\n";
            stackable[31]="stackable/late.stk";stackable[32]="stackable/banned.stk";
            texts["stackable/late.stk"]="[price]\n100\n[value]\n30\n";
            texts["stackable/banned.stk"]=texts["stackable/late.stk"]+"[cannot sell]\n1\n";
            texts["etc/disjoint.etc"]="[cube creation const]\n150 1.12 1.35 0.07 1.48 1.8\n[cube index]\n`[no element]` 10\n[/cube index]\n"
                +"[additional result expand]\n0 0 0 0 1 10158124\n[additional result expand const]\n0 0 0 0 9999 0.19 100\n";
        });
        Check.True(catalog.FindRepair(100050921) is not null&&catalog.FindRepair(999) is null);
        var late=catalog.DisassemblyRewards(100050921,new Random(1));
        Check.Equal(203u,late[10]);Check.Equal(1u,late[10158124]);
        Check.Equal(16960u,catalog.SalePrice(100050921));
        Check.Equal(16960u,catalog.SalePrice(21));
        Check.Equal(6u,catalog.SalePrice(31));
        foreach(uint id in new uint[]{22,32,999})
            Check.Throws<InvalidDataException>(()=>catalog.SalePrice(id));
        var buyer=TownRouteCatalogTests.Character(100);
        foreach(uint id in new uint[]{100050921,31})
            Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(buyer,1,2,id));
        foreach(uint id in new uint[]{10,21,22,999})
            Check.Throws<InvalidDataException>(()=>catalog.DisassemblyRewards(id));
        catalog.PreheatItem(100050921);
        Check.True(late.OrderBy(r=>r.Key).SequenceEqual(catalog.DisassemblyRewards(100050921,new Random(1)).OrderBy(r=>r.Key)));
        return Task.CompletedTask;
    }
    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        bool strict=ResourcePins.Strict;
        try
        {
            ResourcePins.Strict=effective.Settings.GetValue("Resources:StrictContentPins",true);
            VerifyDisassembly(effective);
        }
        finally{ResourcePins.Strict=strict;}
        return Task.CompletedTask;
    }
    private static void VerifyDisassembly(EffectiveConfiguration effective)
    {
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();
        var templates=new LocalPvfItemTemplates(provider);
        var epic=catalog.DisassemblyRewards(100050921,new Random(1));
        Check.Equal(203u,epic[3037]);Check.Equal(1u,epic[10158124]);
        // 副职业分解机与 NPC 分解同以出售价为基数。
        Check.Equal((double)catalog.SalePrice(100050921),new LocalExpertJobCatalog(provider).Equipment(100050921).Value);
        templates.Prepare([3166U,3167U]);Check.True(templates.Get(3166) is not null && templates.Get(3167) is not null);
        foreach(uint id in new uint[]{100310582,101010374})
        {
            catalog.PreheatItem(id);templates.Prepare(catalog.TemplateIds);
            var rewards=catalog.DisassemblyRewards(id,new Random(1));
            Check.True(rewards.ContainsKey(3166));Check.True(rewards.ContainsKey(3037));Check.True(rewards.ContainsKey(10099773));
            Check.True(rewards.All(r=>r.Value>0 && templates.Get(r.Key)?.Kind==LocalItemKind.Stackable));
        }
    }
}
