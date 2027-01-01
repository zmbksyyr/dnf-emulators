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
        yield return("Disassembly independent recipe rejects unverified output weight",IndependentWeight);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Disassembly actual PVF sealed bracelet and katana prepare every reward template",ActualResources);
        yield return("Disassembly actual PVF independent rewards for NPC and expert machines",IndependentRewards);
    }
    private static Task IndependentWeight()
    {
        const string invalid="[independent result]\n[particular item]\n[input index]\n20\n[/input index]\n"
            +"[output index]\n10 999 60\n[/output index]\n[/particular item]\n[/independent result]\n";
        Check.Throws<InvalidDataException>(()=>CommerceTests.FixtureCatalog(equipment:true,disassemblySuffix:invalid).DisassemblyRewards(20));
        return Task.CompletedTask;
    }

    private static Task IndependentRewards()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalCommerceCatalog(provider);
        // 商业目录还会预热契约商品，仅在预热期间沿用服务端的资源校验配置。
        bool strict=ResourcePins.Strict;
        try
        {
            ResourcePins.Strict=effective.Settings.GetValue("Resources:StrictContentPins",true);
            catalog.Prepare();
        }
        finally{ResourcePins.Strict=strict;}
        var templates=new LocalPvfItemTemplates(provider);
        var experts=templates.ExpertJobs;
        var text=provider.ReadText("etc/disjoint.etc",1024*1024);
        var groups=LocalGameplayResourceText.Blocks(LocalGameplayResourceText.Section(text,"independent result"),"particular item");
        var expected=new Dictionary<uint,(int Size,uint Count)>{{10093974,(54,10)},{10161538,(284,4)},{10313057,(155,60)}};
        var seen=new HashSet<uint>();
        var registered=catalog.TemplateIds;
        Check.True(expected.Keys.All(id=>registered.Contains(id)));
        templates.Prepare(expected.Keys);
        foreach(var group in groups)
        {
            var output=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(group,"output index"));
            var inputs=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(group,"input index"));
            uint material=(uint)output[0];
            Check.True(expected.Remove(material,out var row)&&inputs.Length==row.Size);
            Check.True(output is [_,1000,_]&&output[2]==row.Count);
            Check.True(templates.Get(material)?.Kind==LocalItemKind.Stackable);
            foreach(uint id in inputs)
            {
                Check.True(seen.Add(id));
                var rewards=catalog.DisassemblyRewards(id,new Random(1));
                Check.True(rewards.GetValueOrDefault(3037u)>0&&rewards.GetValueOrDefault(material)==row.Count,$"NPC {id}");
                Check.True(experts.Equipment(id).Independent==(material,row.Count),$"Expert {id}");
            }
        }
        Check.True(expected.Count==0&&seen.Count==493);
        foreach(uint id in new uint[]{400320338,400320339})
        {
            catalog.PreheatItem(id);
            Check.Equal(60u,catalog.DisassemblyRewards(id)[10313057]);
        }
        foreach(uint id in new uint[]{400320402,400320478,400320481,400320500})
        {
            Check.Throws<InvalidDataException>(()=>catalog.DisassemblyRewards(id));
            Check.Throws<InvalidDataException>(()=>experts.Equipment(id));
        }

        // 用分解师本人的分解机拆掉坑道戒指，普通产物与独立产物必须同时到账。
        LocalItemTemplate Template(uint id){templates.PrepareGm(id);return templates.GetGm(id)!;}
        var hero=TownRouteCatalogTests.Character(100);
        hero=hero with {Gameplay=hero.Gameplay with {ExpertJob=new(3,0,1,300,[],0)}};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[hero],hero);
        var blank=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,hero.Id,hero.Revision,[]);
        var bag=LocalAssetMutations.PlanGrant(account,blank,LocalGiftBoxRules.Grant(Template(400320338),1,DateTimeOffset.UtcNow,1000));
        var ring=bag.Items.Single() with {InstanceId=Guid.NewGuid()};
        var planner=new LocalExpertJobPlanner(experts,new LocalEquipmentCraftCatalog(provider),Template,(_,_)=>{},new Random(1));
        var plan=planner.Plan(account,hero,bag with {Items=[ring]},new(LocalExpertAction.SelfDisassemble){Slots=[ring.Slot]});
        Check.True(plan.Result.Rewards.Any(r=>r.Template==3037&&r.Granted>0));
        Check.Equal(60u,plan.Result.Rewards.Single(r=>r.Template==10313057).Granted);
        Check.Equal(60u,plan.Assets.Items.Single(r=>r.Template.TemplateId==10313057).Count);
        return Task.CompletedTask;
    }
    private static Task Shapes()
    {
        foreach(uint id in new uint[]{3166,3167})
        {
            var template=LocalPvfItemTemplates.Parse(id,false,Definition,new string('A',64));
            Check.Equal(LocalItemKind.Stackable,template.Kind);Check.Equal((ushort)121,template.FirstBagSlot);
            Check.Equal((ushort)176,template.LastBagSlot);Check.True(!LocalSharedMaterialRules.TrySlot(id,out _));

            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(id,true,Definition,new string('A',64)));
        }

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
        Check.Equal(15264u,catalog.SalePrice(100050921));
        Check.Equal(15264u,catalog.SalePrice(21));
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
        // 副职业与 NPC 分解均沿用九折之前的价值。
        Check.Equal(16960d,new LocalExpertJobCatalog(provider).Equipment(100050921).Value);
        Check.Equal(15264u,catalog.SalePrice(100050921));
        templates.Prepare([12400U]);
        var pants=templates.Get(12400)!;
        Check.Equal((ushort)27,pants.MaximumDurability);
        var item=new LocalItemAsset(Guid.NewGuid(),pants,1,0,10,new(38,27),[],[]);
        Check.Equal(51u,catalog.SalePrice(item,1));
        catalog.PreheatItem(12400);
        Check.Equal(51u,catalog.SalePrice(item,1));
        Check.Equal(17u,catalog.SalePrice(item with {Attributes=new(38,9)},1));
        Check.Equal(0u,catalog.SalePrice(item with {Attributes=new(38,0)},1));
        Check.Equal(9000u,catalog.SalePrice(27677));
        Check.Equal(0u,catalog.SalePrice(100330574));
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
