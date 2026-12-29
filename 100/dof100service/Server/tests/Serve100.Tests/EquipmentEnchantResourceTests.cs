using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class EquipmentEnchantResourceTests
{
    private static readonly string Hash=new('A',64),CardHash=new('B',64);
    private const string Bead="[name]\n`Synthetic shoe bead`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[stackable type]\n`[enchant waste]` 0\n[monster card id]\n7002\n[/monster card id]\n";
    private const string Card="[name]\n`Synthetic card`\n[stackable type]\n`[material expert job]` 1\n[item category]\n`monster card`\n[/item category]\n[string data]\n`synthetic.img` `[shoes]` `[waist]`\n[/string data]\n[enchant table]\n[enchant index]\n0\n[stuck resistance]\n3\n[/enchant index]\n[enchant index]\n2\n[stuck resistance]\n5\n[/enchant index]\n[/enchant table]\n";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Equipment enchant bead resolves card identity, permitted types, upgrades and target intersections",Definition);
        yield return ("Random title tables, beads and worn rows keep their packed entry",RandomTitles);
        yield return ("Equipment enchant bead resolves missing templates on demand and accepts expiring beads",OnDemand);
        yield return ("Equipment enchant beads ignore descriptive fields and keep level, item level and material rules",Lenient);
        yield return ("Equipment enchant resources reject ambiguous identities, unsupported use rules and malformed card tables",Reject);
        yield return ("Equipment craft material subtype1 admission and bead account-after-trade metadata stay explicit",Templates);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Random title beads roll a weighted entry and keep it across relogin",RandomTitleStore);
        yield return ("Equipment enchant actual100 shoe and waist beads resolve their monster cards",ActualResources);
    }
    private static Task RandomTitles()
    {
        var tables=LocalEquipmentCraftCatalog.ParseRandomTitles("[index]\n7 1 1 0 `[swordman]` 4 1 2 2 30 `[at fighter]` 5 1 `[at fighter]` 6 2 9 1 70 `[swordman]` 8 1\n[/index]\n\n[index]\n10002 1 1 100 `[fighter]` 4 1\n[/index]\n");
        Check.True(tables[7].SequenceEqual(new[]{(7u|2u<<16,30),(7u|9u<<16,70)}));
        const string bead="[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[stackable type]\n`[auto enchant]` 0\n[string data]\n`[title name]`\n[/string data]\n[random title enchant]\n7\n[bead limited usable item]\n8001 8002\n[/bead limited usable item]\n";
        var definition=LocalEquipmentCraftCatalog.ParseRandomEnchant(7001,bead,Hash,tables);
        Check.True(definition.CardTemplateId==0&&definition.EquipmentTypes.Single()=="[title name]"&&definition.LimitedTemplateIds.Length==2);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseRandomEnchant(7001,bead.Replace("\n7\n","\n8\n"),Hash,tables));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseRandomTitles("[index]\n7 1 2 100 `[swordman]` 4 1\n[/index]\n"));
        // 外观包在 +49 写词条长度和四字节值，其余字段顺延。
        var raw=new byte[119];var plain=LocalEquipmentPackets.NativeActorRow(new(13,8001,1,0,raw));
        BitConverter.GetBytes(7u|9u<<16).CopyTo(raw,97);
        var worn=LocalEquipmentPackets.NativeActorRow(new(13,8001,1,0,raw));
        Check.Bytes([..plain[..49],4,0,0,0,7,0,9,0,..plain[53..]],worn);
        return Task.CompletedTask;
    }
    private static async Task RandomTitleStore()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var templates=new LocalPvfItemTemplates(provider);
        var catalog=new LocalEquipmentCraftCatalog(provider,items:templates);
        const uint title=400330357,random=490709987;
        var rule=catalog.FindEnchant(random)??throw new InvalidDataException("Missing 日月争辉称号宝珠");
        Check.True(rule.LimitedTemplateIds.Contains(title)&&rule.RandomOptions.All(o=>(ushort)o.Option==10002));
        var f=await LocalGmGameTests.New("title-bead",weight:1000000);
        string path=Path.Combine(Program.Work,"title-bead-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,f.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        LocalAccountSnapshot account=null!;LocalAssetsSnapshot assets=null!;
        async Task Login(Guid session)
        {
            using(var login=await store.PrepareLoginAsync(session,default)){login.Commit();account=login.Proposed;}
            using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
            {select.Commit();account=select.Proposed;}
            assets=await store.ReadAssetsAsync(account,default);
        }
        LocalAssetGrant Grant(uint id,uint count)
        {templates.PrepareGm(id);return LocalGiftBoxRules.Grant(templates.GetGm(id)!,count,DateTimeOffset.UtcNow);}
        LocalItemAsset Title()=>LocalItemRules.All(assets).Single(i=>i.Template.TemplateId==title);
        async Task Enchant(uint bead,int seed)
        {
            catalog.PrepareUse(title,bead);
            var plan=LocalEquipmentCraftRules.Plan(account,assets,new(1,LocalEquipmentCraftMethod.Enchant,0,Title().Slot,title,
                SourceSlot:LocalItemRules.All(assets).Single(i=>i.Template.TemplateId==bead).Slot),catalog,templates,0,seed);
            using var write=await store.PrepareEquipmentCraftAsync(account,assets,plan.Assets,catalog,templates,default);
            write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;
        }
        uint Saved()
        {
            using var db=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False");db.Open();
            using var sql=db.CreateCommand();
            sql.CommandText=$"SELECT coalesce(sum(random_title_enchant),0) FROM native_item_growth WHERE template={title}";
            return (uint)(long)sql.ExecuteScalar()!;
        }
        var first=Guid.NewGuid();await Login(first);
        var stock=LocalAssetMutations.PlanChange(account,assets,[],[Grant(title,1),Grant(random,3)],new());
        using(var save=await store.PrepareGameplayChangeAsync(account,assets,account.Selected! with {Level=100},stock,default))
        {save.Commit();account=save.ProposedAccount;assets=save.ProposedAssets;}
        await Enchant(random,0);
        Check.Equal(rule.RandomOptions[0].Option,Title().Attributes.RandomTitleEnchant);
        await Enchant(random,rule.RandomOptions[0].Weight);
        uint rolled=rule.RandomOptions[1].Option;
        Check.Equal(rolled,Title().Attributes.RandomTitleEnchant);
        Check.Equal(rolled,BitConverter.ToUInt32(LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(Title())),97));
        Check.Equal(rolled,Saved());
        Check.Equal(1u,LocalItemRules.All(assets).Single(i=>i.Template.TemplateId==random).Count);
        // 同一份存档重新登录后词条还在。
        await store.ReleaseOwnerAsync(first,default);await Login(Guid.NewGuid());
        Check.Equal(rolled,Title().Attributes.RandomTitleEnchant);
        // 固定卡片会替换随机词条，反过来也一样。
        var carded=LocalEquipmentCraftRules.WithAttributes(Title(),Title().Attributes with {RandomTitleEnchant=0,Enchantment=490706126});
        var mixed=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(i=>i.Template.TemplateId==title?carded:i));
        var replaced=LocalEquipmentCraftRules.Plan(account,mixed,new(2,LocalEquipmentCraftMethod.Enchant,0,carded.Slot,title,
            SourceSlot:LocalItemRules.All(mixed).Single(i=>i.Template.TemplateId==random).Slot),catalog,templates,0,0);
        var final=LocalItemRules.All(replaced.Assets).Single(i=>i.Template.TemplateId==title);
        Check.True(final.Attributes.Enchantment==0&&final.Attributes.RandomTitleEnchant==rule.RandomOptions[0].Option);
    }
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
    // 复仇之混沌恶神奥兹玛宝珠只因 [icon mark]/[bidding start price] 就被拒：说明字段不再影响附魔。
    private static Task Lenient()
    {
        var bead=LocalEquipmentCraftCatalog.ParseEnchant(7001,Bead.Replace("[minimum level]\n1\n","[minimum level]\n85\n")
            +"[maximum level]\n100\n[icon mark]\n`x.img` 3\n[bidding start price]\n1000\n[never seen before]\n`text` 5\n[action usable place]\n`[town]`\n[/action usable place]\n"
            +"[check usable itemlevel]\n100 100\n[need material]\n10015553 1 10154439 500\n[/need material]\n[target item id]\n8001 8001\n[/target item id]\n",Hash,
            Card.Replace("[item category]\n`monster card`\n[/item category]\n",string.Empty).Replace("`[shoes]` `[waist]`","`[creature]` `[shoes]` `[shoes]`"),CardHash);
        Check.Equal(85,bead.MinimumLevel);Check.Equal(100,bead.MaximumLevel);Check.Equal(100,bead.MinimumItemLevel);Check.Equal(100,bead.MaximumItemLevel);
        Check.Equal(2,bead.Materials.Count);Check.Equal(500U,bead.Materials[10154439]);
        Check.Equal("[shoes]",bead.EquipmentTypes.Single());Check.Equal(8001U,bead.TargetTemplateIds.Single());
        return Task.CompletedTask;
    }
    private static Task Reject()
    {
        foreach(string bead in new[]{Bead.Replace("7002","7002 7003"),Bead.Replace("7002","0"),
            Bead+"[enchant index]\n7003\n",Bead.Replace("`[all]`","`[swordman]`"),Bead+"[target item id]\n0\n",
            Bead+"[need material]\n10015553\n",Bead+"[check usable itemlevel]\n100\n",
            Bead+"[variable need material]\n3227 5\n",Bead+"[action type]\n`[add fatigue]` 10\n"})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftCatalog.ParseEnchant(7001,bead,Hash,Card,CardHash));
        foreach(string card in new[]{Card.Replace("`[shoes]` `[waist]`","`[creature]`"),Card.Replace("`[shoes]` `[waist]`","`[shoes]` junk"),
            Card.Replace("[material expert job]","[material]"),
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
        Check.True(catalog.FindEnchant(3619) is null);
        // 用户实报：奥兹玛宝珠（可交易版/账号绑定版）附魔 100 级魔法石。
        foreach(uint ozma in new uint[]{490021385,490021750})
        {
            var stone=catalog.FindEnchant(ozma)??throw new InvalidDataException("Ozma bead is rejected");
            Check.Equal(490021384U,stone.CardTemplateId);Check.True(stone.EquipmentTypes.Contains("[magic stone]"));
        }
        catalog.Prepare([100353401U]);
        Check.Equal("[magic stone]",(catalog.FindEquipment(100353401)??throw new InvalidDataException("Magic stone missing")).EquipmentType);
        catalog.Prepare([400330361,400330362]);
        var title=catalog.FindEnchant(490708470)??throw new InvalidDataException("Missing 九霄之誉五气朝元");
        Check.True(title.CardTemplateId==490706126&&title.LimitedTemplateIds.SequenceEqual(new uint[]{400330361,400330362})
            &&title.LimitedTemplateIds.All(id=>catalog.FindEquipment(id)?.EquipmentType=="[title name]"));
        var librarian=catalog.FindEnchant(490708055)??throw new InvalidDataException("Missing 图书管理员希瑞");
        Check.True(librarian.CardTemplateId==490708058&&librarian.EquipmentTypes.SequenceEqual(new[]{"[weapon]"}));
        // 不只核对卡片目录：用发放出的完整实例跑实际附魔扣珠、覆盖旧附魔、保留强化。
        var c=TownRouteCatalogTests.Character(100);
        c=c with {Gameplay=c.Gameplay with {Initialized=true,Progression=c.Gameplay.Progression with {Hp=100}}};
        var account=new LocalAccountSnapshot("enchant",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[c],c);
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,1,c.Id,c.Revision,[]);
        foreach(var (gear,bead,card) in new (uint,uint,uint)[]{
            (400330361,490708470,490706126),(100353401,490021385,490021384),
            (100353401,490021750,490021384),(101040192,490708055,490708058)})
        {
            catalog.PrepareUse(gear,bead);templates.PrepareGm(gear);templates.PrepareGm(bead);
            LocalAssetGrant Grant(uint id)=>LocalGiftBoxRules.Grant(templates.GetGm(id)!,1,DateTimeOffset.UtcNow);
            var input=LocalAssetsRules.PlanGrant(account,empty,Grant(gear),Grant(bead));
            var rows=input.Items.Select(row=>row with {InstanceId=Guid.NewGuid()}).ToImmutableArray();
            if(gear==100353401)
            {
                var stone=rows.Single(row=>row.Template.TemplateId==gear);
                rows=rows.Replace(stone,LocalEquipmentCraftRules.WithAttributes(stone,
                    stone.Attributes with {Reinforcement=13,Enchantment=490021384}));
            }
            input=input with {Items=rows,Weapons=input.Weapons.Select(w=>w with
                {Weapon=w.Weapon with {InstanceId=Guid.NewGuid()}}).ToImmutableArray()};
            var target=LocalItemRules.All(input).Single(row=>row.Template.TemplateId==gear);
            var request=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Enchant,0,target.Slot,gear,
                SourceSlot:rows.Single(row=>row.Template.TemplateId==bead).Slot);
            var result=LocalEquipmentCraftRules.Plan(account,input,request,catalog,templates,0);
            var after=LocalItemRules.All(result.Assets).Single();
            Check.Equal(target.InstanceId,after.InstanceId);Check.Equal(card,after.Attributes.Enchantment);
            Check.Equal(target.Attributes.Reinforcement,after.Attributes.Reinforcement);
        }
        return Task.CompletedTask;
    }
    private static Task Templates()
    {
        const string material="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[free]`\n[item group name]\n`stuff etc`\n[stackable type]\n`[material]` 1\n";
        foreach(uint id in new uint[]{3242,10313057})
        {
            string definition=id==3242?material:material.Replace("[free]","[trade]").Replace("stuff etc","mineral stuff");
            Check.True(LocalPvfItemTemplates.Parse(id,false,definition,Hash) is {Kind:LocalItemKind.Stackable,FirstBagSlot:121,AccountAfterFirstTrade:false});

        }

        string bead=Bead+"[trade limit]\n1 `[account]`\n[stack limit]\n1000\n";
        var template=LocalPvfItemTemplates.Parse(7001,false,bead,Hash);
        Check.True(template is {PvfGiftItem:true,AccountAfterFirstTrade:true,StackLimit:1000,FirstBagSlot:65});
        Check.Equal(template,LocalPvfGiftItemTemplates.Parse(7001,false,bead,Hash));

        return Task.CompletedTask;
    }
}
