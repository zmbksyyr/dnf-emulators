using System.Collections.Immutable;
using Microsoft.Extensions.Configuration;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class TownCommerceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Town commerce shared map permissions phase precedence and exact NPC shop ownership",()=>Run(Scenes));
        yield return("Town commerce dynamic sale aliases never substitute an indexed shop or grant purchase access",()=>Run(DynamicSale));
        yield return("Town commerce default hidden quest visibility ambiguous roles and missing resources fail closed",()=>Run(Visibility));
        yield return("Town commerce signed offscreen NPC rows preserve visible neighbours without admitting hidden coordinates",()=>Run(OffscreenNpcs));
        yield return("Town commerce completed mandatory quest descendants restore earlier hides without opening unrelated or ambiguous histories",()=>Run(VisibilityRestoration));
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Town commerce actual full PVF directory admits ordinary regional merchants and changed story variants",Actual);}
    private static Task Run(Action action){action();return Task.CompletedTask;}
    private static LocalCharacter Character(params ushort[] cleared)=>TownRouteCatalogTests.Character(30,cleared) with {Town=40,Area=4};
    internal const string Permission="[need level]\n20\n[need quest]\n10 11\n[/need quest]\n[need quest or]\n12 13\n[/need quest or]\n[except quest]\n14\n[/except quest]\n";
    private static string Phase(int id,int index,string kind="completed quest")=>$"[phase shift]\n[condition]\n`[{kind}]` {id}\n[phase Index]\n{index}\n[/phase shift]\n";
    internal static LocalCommerceCatalog Fixture(Action<Dictionary<string,string>,Dictionary<string,IReadOnlyDictionary<long,string>>>? change=null)
        =>CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            ((Dictionary<long,string>)indices["town"])[40]="town/region.twn";
            texts["town/region.twn"]="[area]\n4 `base.map`\n[permission]\n"+Permission+"[/permission]\n[phase]\n`first.map` `second.map`\n[/phase]\n[/area]\n"+Phase(200,0)+Phase(100,1);
            texts["map/base.map"]="[NPC]\n1 `[left]` 100 100 0\n[/NPC]\n";
            texts["map/first.map"]="[NPC]\n2 `[right]` 150 100 0\n[/NPC]\n";
            texts["map/second.map"]="[NPC]\n3 `[right]` 200 100 0\n[/NPC]\n";
            for(int id=2;id<=3;id++)
            {
                ((Dictionary<long,string>)indices["npc"])[id]=$"npc/n{id}.npc";
                ((Dictionary<long,string>)indices["itemshop"])[id+1]=$"itemshop/n{id}.shp";
                texts[$"npc/n{id}.npc"]=$"[role]\n`[item shop]` {id+1}\n[/role]\n";
                texts[$"itemshop/n{id}.shp"]=texts["itemshop/local.shp"].Replace("[NPC]\n1",$"[NPC]\n{id}",StringComparison.Ordinal);
            }
            change?.Invoke(texts,indices);
        });
    private static void Scenes()
    {
        var catalog=Fixture();var c=Character(10,11,12);
        catalog.RequirePurchaseShop(c,1,2);Check.Equal(5u,catalog.ResolveNpc(c,1,2,10).UnitPrice);catalog.RequireDisassembly(c,1);
        Check.Equal(2,catalog.TownCount);Check.Equal(2,catalog.AreaCount);Check.Equal(3,catalog.ShopCount);
        foreach(var invalid in new[]{c with {Town=39},c with {Area=3}})Check.Throws<InvalidDataException>(()=>catalog.RequirePurchaseShop(invalid,1,2));
        // 服务端的剧情记录与客户端不同步时，区域内任一阶段出现的商人仍可交易。
        foreach(var behind in new[]{c with {Level=19},Character(10,12),Character(10,11),Character(10,11,12,14),
            c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.SetItem(10,0)}}}})
            foreach(var (npc,shop) in new[]{(1u,2u),(2u,3u),(3u,4u)})catalog.RequirePurchaseShop(behind,npc,shop);
        catalog.RequirePurchaseShop(Character(10,11,13),1,2);
        var shared=Fixture((t,_)=>t["itemshop/local.shp"]=t["itemshop/local.shp"].Replace("[NPC]\n1","[NPC]\n2"));
        shared.RequirePurchaseShop(c,2,2);Check.Equal(5u,shared.ResolveNpc(c,2,2,10).UnitPrice);Check.Equal(1,shared.SharedShopPlacementCount);
        Check.Throws<InvalidDataException>(()=>shared.RequirePurchaseShop(c,1,2));
        shared.RequirePurchaseShop(Character(10,11,12,200),2,2);
        Check.Throws<InvalidDataException>(()=>catalog.RequirePurchaseShop(c,1,3));catalog.RequirePurchaseShop(c,2,3);
        catalog.RequirePurchaseShop(Character(10,11,12,100),3,4);
        catalog.RequirePurchaseShop(Character(10,11,12,100,200),2,3);
        Check.Throws<InvalidDataException>(()=>catalog.RequireDisassembly(Character(10,11,12,200),2));
        var eventCatalog=Fixture((t,_)=>t["town/region.twn"]+=Phase(1,0,"depend townarea event"));eventCatalog.RequirePurchaseShop(c,1,2);
        var unknownEvent=Fixture((t,_)=>t["town/region.twn"]+=Phase(0,0,"by event"));
        unknownEvent.RequirePurchaseShop(c,1,2);unknownEvent.RequirePurchaseShop(Character(10,11,12,200),2,3);
        Fixture((t,_)=>t["town/region.twn"]+=Phase(1,0,"recent clear dungeon")).RequirePurchaseShop(c,1,2);
        Check.Throws<InvalidDataException>(()=>Fixture((t,_)=>t.Remove("map/first.map")).RequirePurchaseShop(Character(10,11,12,200),2,3));
        Fixture((t,_)=>t["town/region.twn"]=t["town/region.twn"].Replace("[except quest]","[unknown quest]").Replace("[/except quest]","[/unknown quest]")).RequirePurchaseShop(c,1,2);
        Check.Throws<InvalidDataException>(()=>Fixture((t,_)=>t["map/base.map"]="[NPC]\n1 `[left]` 1 1 0 [condition] 9\n[/NPC]\n").RequirePurchaseShop(c,1,2));
        Check.Throws<InvalidDataException>(()=>Fixture((t,_)=>t["itemshop/local.shp"]=t["itemshop/local.shp"].Replace("[NPC]\n1","[NPC]\n2")).RequirePurchaseShop(c,1,2));
    }
    private static void DynamicSale()
    {
        var c=Character(10,11,12);var catalog=Fixture();
        Check.Throws<InvalidDataException>(()=>catalog.RequirePurchaseShop(c,1,400001221));
        Check.Throws<InvalidDataException>(()=>catalog.ResolveNpc(c,1,400001221,10));
        Check.Throws<InvalidDataException>(()=>catalog.RequirePurchaseShop(c,1,999));
        var indexed=Fixture((texts,indices)=>
        {
            ((Dictionary<long,string>)indices["itemshop"])[400001221]="itemshop/n2.shp";
            texts["npc/n2.npc"]="[role]\n`[item shop]` 400001221\n[/role]\n";
        });
        Check.Throws<InvalidDataException>(()=>indexed.RequirePurchaseShop(c,1,400001221));
        indexed.RequirePurchaseShop(c,2,400001221);
        indexed.RequirePurchaseShop(Character(10,11,12,200),2,400001221);
        var disassembler=Fixture((texts,_)=>texts["npc/local.npc"]="[role]\n`[disjoint item]` 0\n[/role]\n");
        disassembler.RequireDisassembly(c,1);
        Check.Throws<InvalidDataException>(()=>disassembler.RequirePurchaseShop(c,1,400001221));
    }
    private static string Visible(string condition,string visibility)=>$"[npc visibility]\n[npc]\n1\n[/npc]\n[condition]\n`[{condition}]`\n[visibility]\n`[{visibility}]`\n[/npc visibility]\n";
    private static void OffscreenNpcs()
    {
        var c=Character(10,11,12);
        string Row(int id,string x,string y)=>$"{id} `[left]` {x} {y} 0";
        LocalCommerceCatalog Parse(string body)=>Fixture((t,_)=>{t["map/base.map"]="[NPC]\n"+body+"\n[/NPC]\n";t["map/first.map"]="";});
        foreach(string body in new[]{Row(2,"-156","89")+"\n"+Row(1,"473","105"),
            Row(1,"473","105")+"\n"+Row(2,"2","-1"),Row(1,"+473","+105")+"\n"+Row(2,"-32768","0")})
        {
            var catalog=Parse(body);catalog.RequirePurchaseShop(c,1,2);
            Check.Throws<InvalidDataException>(()=>catalog.RequirePurchaseShop(c,2,3));
        }
        foreach(string bad in new[]{Row(1,"-1","100"),Row(1,"100","-1"),Row(1,"473","105")+"\n"+Row(2,"-32769","0"),
            Row(1,"473","105")+"\n"+Row(2,"32768","0"),Row(1,"473","105")+"\n"+Row(2,"bad","0"),
            Row(1,"473","105")+" [condition] 7"})
            Check.Throws<InvalidDataException>(()=>Parse(bad).RequirePurchaseShop(c,1,2));
        var conditional=Fixture((t,_)=>t["map/base.map"]="[condition]\n1\n[NPC]\n"+Row(1,"473","105")+"\n[/NPC]\n[/condition]\n");
        Check.Throws<InvalidDataException>(()=>conditional.RequirePurchaseShop(c,1,2));
    }
    private static void VisibilityRestoration()
    {
        LocalCommerceCatalog Parse(string requirements="[pre required quest]\n16\n[/pre required quest]\n",string middle="",string earlier="",bool clearHide=true)
            =>Fixture((texts,indices)=>
            {
                indices["quest"]=new Dictionary<long,string>{{15,"quest/show.qst"},{16,"quest/hide.qst"},{17,"quest/middle.qst"}};
                texts["quest/show.qst"]=Visible("clear","show")+requirements;
                texts["quest/hide.qst"]=Visible("accept","hide")+(clearHide?Visible("clear","hide"):"")+earlier;
                texts["quest/middle.qst"]=middle;
            });
        var hidden=Character(10,11,12,16);var restored=Character(10,11,12,15,16,17);
        var catalog=Parse();Check.Throws<InvalidDataException>(()=>catalog.RequirePurchaseShop(hidden,1,2));catalog.RequirePurchaseShop(restored,1,2);
        Check.Throws<InvalidDataException>(()=>catalog.RequirePurchaseShop(restored with {Gameplay=restored.Gameplay with
            {Quests=restored.Gameplay.Quests with {Cleared=restored.Gameplay.Quests.Cleared.SetItem(15,0)}}},1,2));
        var active=restored with {Gameplay=restored.Gameplay with {Quests=restored.Gameplay.Quests with
            {Active=restored.Gameplay.Quests.Active.Add(16,new(new string('A',64),[1],ImmutableHashSet<string>.Empty))}}};
        Check.Throws<InvalidDataException>(()=>catalog.RequirePurchaseShop(active,1,2));
        string Required(string rows)=>"[pre required quest]\n"+rows+"\n[/pre required quest]\n";
        Parse(Required("17"),Required("16")).RequirePurchaseShop(restored,1,2); // Indirect order, not numeric ID order.
        Parse(Required("16 17")).RequirePurchaseShop(restored,1,2); // Every member of this AND group is required.
        Parse(Required("16")+Required("17"),Required("16")).RequirePurchaseShop(restored,1,2); // Both OR branches imply the earlier quest.
        foreach(var blocked in new[]{Parse(""),Parse(Required("17")),Parse(Required("16")+Required("17")),
            Parse(Required("16"),earlier:Required("15")),Parse(Required("17"),Required("17")),
            Parse("[pre required quest]\n16\n"),Parse(Required("{7=``}16")),Parse(Required("0")),Parse(Required("18"))})
            Check.Throws<InvalidDataException>(()=>blocked.RequirePurchaseShop(restored,1,2));
        // A clear-show in the same quest follows its accept-hide, but does not
        // override another hide explicitly declared at the same clear boundary.
        var same=Fixture((texts,indices)=>{indices["quest"]=new Dictionary<long,string>{{15,"quest/same.qst"}};
            texts["quest/same.qst"]=Visible("accept","hide")+Visible("clear","show");});
        same.RequirePurchaseShop(restored,1,2);
        var ambiguous=Fixture((texts,indices)=>{indices["quest"]=new Dictionary<long,string>{{15,"quest/same.qst"}};
            texts["quest/same.qst"]=Visible("clear","hide")+Visible("clear","show");});
        Check.Throws<InvalidDataException>(()=>ambiguous.RequirePurchaseShop(restored,1,2));
    }
    private static void Visibility()
    {
        void Resources(Dictionary<string,string> texts,Dictionary<string,IReadOnlyDictionary<long,string>> indices)
        {
            texts["etc/hiddenNpc.etc"]="[hidden npc]\n1\n[/hidden npc]\n[npc visibility quest sequence]\n[/npc visibility quest sequence]\n";
            indices["quest"]=new Dictionary<long,string>{{15,"quest/show.qst"},{16,"quest/hide.qst"}};
            texts["quest/show.qst"]=Visible("clear","show");texts["quest/hide.qst"]=Visible("accept","hide");
        }
        var c=Character(10,11,12);var catalog=Fixture(Resources);
        Check.Throws<InvalidDataException>(()=>catalog.RequirePurchaseShop(c,1,2));
        var shown=Character(10,11,12,15);catalog.RequirePurchaseShop(shown,1,2);
        var active=shown with {Gameplay=shown.Gameplay with {Quests=shown.Gameplay.Quests with {Active=shown.Gameplay.Quests.Active.Add(16,new(new string('A',64),[1],ImmutableHashSet<string>.Empty))}}};
        Check.Throws<InvalidDataException>(()=>catalog.RequirePurchaseShop(active,1,2));
        Check.Throws<InvalidDataException>(()=>catalog.RequirePurchaseShop(Character(10,11,12,15,16),1,2));
        var hiddenShared=Fixture((t,i)=>{Resources(t,i);t["itemshop/local.shp"]=t["itemshop/local.shp"].Replace("[NPC]\n1","[NPC]\n2");});
        Check.Throws<InvalidDataException>(()=>hiddenShared.RequirePurchaseShop(c,2,2));hiddenShared.RequirePurchaseShop(shown,2,2);
        Check.Throws<InvalidDataException>(()=>Fixture((t,i)=>{Resources(t,i);t["quest/show.qst"]=Visible("clearable","show");}).RequirePurchaseShop(shown,1,2));
        Check.Throws<InvalidDataException>(()=>Fixture((t,i)=>{Resources(t,i);t["quest/show.qst"]=Visible("clear","show").Replace("[npc]\n1","[npc]\n{7=``}1");}).RequirePurchaseShop(shown,1,2));
        var ambiguous=Fixture((t,_)=>t["npc/local.npc"]+="[role]\n`[item shop]` 2\n[/role]\n");
        Check.Throws<InvalidDataException>(()=>ambiguous.RequirePurchaseShop(c,1,2));Check.True(ambiguous.MerchantGaps.Any(g=>g.Npc==1));
        var missing=Fixture((t,_)=>t.Remove("itemshop/local.shp"));Check.Throws<InvalidDataException>(()=>missing.RequirePurchaseShop(c,1,2));
        missing.RequirePurchaseShop(Character(10,11,12,200),2,3);
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        bool saved=ResourcePins.Strict;
        try
        {
            ResourcePins.Strict=config.Settings.GetValue("Resources:StrictContentPins",true);
            return Actual(config);
        }
        finally{ResourcePins.Strict=saved;}
    }

    private static Task Actual(EffectiveConfiguration config)
    {
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();
        var templates=new LocalPvfItemTemplates(provider);templates.Prepare(catalog.TemplateIds);Check.True(templates.Get(2500000) is not null);
        Check.Equal(92,catalog.TownCount);Check.Equal(462,catalog.AreaCount);Check.True(catalog.MerchantCount>80&&catalog.ShopCount>80);
        var c=TownRouteCatalogTests.Character(100,3156,3159,3161,3194) with {Town=40,Area=1};
        catalog.RequirePurchaseShop(c,11,4);catalog.RequirePurchaseShop(c with {Area=4},317,95);catalog.RequirePurchaseShop(c with {Area=7},317,95);
        catalog.RequirePurchaseShop(c with {Area=3},30,33);Check.Equal(10000u,catalog.ResolveNpc(c with {Area=3},30,33,2500000).UnitPrice);
        Check.Throws<InvalidDataException>(()=>catalog.RequirePurchaseShop(c,317,95));Check.Throws<InvalidDataException>(()=>catalog.RequirePurchaseShop(c,11,95));
        var storm=c with {Area=7,Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Add(6352,1)}}};
        catalog.RequirePurchaseShop(storm,100000425,400000106);catalog.RequirePurchaseShop(storm,317,95);
        catalog.RequirePurchaseShop(c with {Area=0},30,33); // 达芙妮：未记录联军营地剧情时也能在西海岸交易
        byte jelva=checked((byte)provider.ReadIndex("town",1048576).Entries.Single(row=>row.Value.Equals("Town/Jelva.twn",StringComparison.OrdinalIgnoreCase)).Key);
        var shared=TownRouteCatalogTests.Character(100,3779) with {Town=jelva,Area=2};
        catalog.RequireNpc(shared,354);catalog.RequirePurchaseShop(shared,317,95);
        Check.Throws<InvalidDataException>(()=>catalog.RequirePurchaseShop(shared,354,95));Check.True(catalog.SharedShopPlacementCount>0);
        File.WriteAllText(Path.Combine(Program.Work,"town-commerce-coverage.json"),JsonSerializer.Serialize(new{catalog.TownCount,catalog.AreaCount,catalog.MerchantCount,catalog.ShopCount,catalog.SharedShopPlacementCount,catalog.SceneGaps,catalog.MerchantGaps},new JsonSerializerOptions{WriteIndented=true}));
        return Task.CompletedTask;
    }
}
