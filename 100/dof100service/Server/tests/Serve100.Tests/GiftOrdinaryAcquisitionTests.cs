using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class GiftOrdinaryAcquisitionTests
{
    private const string Hash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static readonly DateTimeOffset Now=DateTimeOffset.Parse("2026-10-26T23:00:00+08:00");
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Gift intact ordinary families preserve containers expiry and shared-material rejection",Rules);
        yield return("Gift fresh monster cards preserve ordinary state and reject ambiguous classifications",Cards);
        yield return("Gift reward exceptions reject conflicting fields and unrelated item families",RewardGuards);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual gift intact disguise quality cube and material rewards retain complete acquisition",Actual);
        yield return("Actual gift fresh monster cards retain resource identity and ordinary professional slots",ActualCards);
        yield return("Actual revival coin sources credit the coin wallet while non-target gift rewards keep identity",ActualRevivalCoinGift);
        yield return("Actual Toby conquest wisdom and golden ticket boxes grant complete rewards",ActualEventBoxes);
    }
    private static Task RewardGuards()
    {
        const string header="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n";
        const string box=header+"[stackable type]\n`[booster]` 0\n[usable period]\n7\n[stack limit]\n1\n";
        void Reject(uint id,string text)=>Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(id,false,text,Hash));
        Reject(490014072,box+"[usable period]\n8\n");
        Reject(490014073,box+"[stack limit]\n2\n");
        var repeated=LocalPvfGiftItemTemplates.Parse(900101,false,box+"[usable period]\n7\n[stack limit]\n1\n",Hash);
        Check.Equal(7u*86400,repeated.RelativeLifetimeSeconds);Check.Equal(1u,repeated.StackLimit);
        Reject(900101,box+"[usable period]\n9\n");
        Reject(900101,box+"[stack limit]\n2\n");
        const string weapon=header+"[equipment type]\n`[weapon]` 24\n[durability]\n40\n[usable period]\n2\n";
        var copy=LocalPvfGiftItemTemplates.Parse(900102,true,weapon+"[usable period]\n2\n",Hash);
        Check.Equal(2u*86400,copy.RelativeLifetimeSeconds);Check.Equal((ushort)40,copy.MaximumDurability);
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(900102,true,weapon+"[usable period]\n3\n",Hash));
        Reject(490017646,header.Replace("level]\n1","level]\n0")+"[stackable type]\n`[waste]` 0\n");
        Reject(900101,header+"[stackable type]\n`[upgradable legacy]` 1\n[fix upgrade]\n0\n[int data]\n123 1000 1\n");
        const string ticket="[stackable type]\n`[etc]` 1\n[usable period]\n30\n[stack limit]\n1\n"
            +"[trade limit]\n1 `[account]`\n[check usable itemlevel]\n55 100\n[equipment amplify reinforcement ticket]\n7 30 `fixed` -1\n";
        Reject(490708576,ticket);
        Reject(490708575,ticket.Replace("amplify ",""));
        Reject(490708575,ticket.Replace("55 100","55 105"));
        return Task.CompletedTask;
    }

    private static Task ActualEventBoxes()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var boxes=new LocalPvfGiftBoxCatalog(resources);
        boxes.Prepare([490017643,490013868,490013873,490709097,490709477,490708560]);
        LocalGiftBoxDefinition Box(uint id)=>boxes.Get(id)??throw new InvalidDataException($"{id}: {boxes.UnavailableReasons.GetValueOrDefault(id)}");
        var now=DateTimeOffset.UtcNow;
        var character=new LocalCharacter(1,0,"EVENT",0,100,0,0,new CommerceIntegrationTests.Characters().Get(0)!.Stats,38,0,0,0,0,0,Hash)
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100}}};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character,0);
        LocalAssetsSnapshot Inventory(LocalItemTemplate template,uint count=1)
        {
            var grant=LocalGiftBoxRules.Grant(template,count,now);
            var item=new LocalItemAsset(Guid.NewGuid(),template,count,0,74,grant.Attributes,grant.Raw119,[]);
            return new(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Items=[item]};
        }
        LocalGiftBoxPlan Open(uint id,ulong roll=0)
        {
            var box=Box(id);
            foreach(var entry in box.RandomPools.SelectMany(pool=>pool.Entries))
                Check.True(entry.Reward.UnavailableReason is null,$"{id} -> {entry.Reward.TemplateId}: {entry.Reward.UnavailableReason}");
            return LocalGiftBoxRules.Plan(account,Inventory(box.Template),74,[],box,now,random:_=>roll);
        }
        uint[] revivalSources=[490705120,490705688,490706536,490707049,490707729,490708953,490709465];
        boxes.Prepare(revivalSources);
        foreach(uint id in revivalSources)
        {
            var source=Box(id);
            var result=LocalGiftBoxRules.Plan(account,Inventory(source.Template,3),74,[],source,now,random:_=>0,openCount:2);
            Check.Equal(2L,result.Assets.Coin);
            Check.Equal(1u,result.Assets.Items.Single().Count);
            Check.Equal(id,result.Assets.Items.Single().Template.TemplateId);
        }
        Check.True(Open(490013868).Rewards.Select(r=>r.TemplateId).SequenceEqual([400330263u,490014273u,490013869u]));
        var toby=Open(490017643);
        Check.True(toby.Rewards.Select(r=>(r.TemplateId,r.Count)).SequenceEqual([(400330301u,1u),(490017646u,5u),(490017644u,1u)]));
        Check.Equal(5u,toby.Assets.Items.Single(i=>i.Template.TemplateId==490017646).Count);
        Check.True(Open(490013873).Rewards.Select(r=>r.TemplateId).SequenceEqual([490014071u,490014072u,490014073u]));
        foreach(uint id in new uint[]{490014072,490014073})
        {
            Check.Equal(7*86400u,Box(id).Template.RelativeLifetimeSeconds);
            Check.Equal(1u,Box(id).Template.StackLimit);
            Check.Equal(3,Open(id).Rewards.Length);
        }
        foreach(var (roll,id) in new (ulong,uint)[]{(0,490708575),(8500,490708576),(9700,490708577),(9900,490708578)})
        {
            var reward=Open(490708560,roll).Rewards.Single();
            Check.Equal(id,reward.TemplateId);
            Check.True(reward.Template is {AccountAfterFirstTrade:true,RelativeLifetimeSeconds:2592000,StackLimit:1});
        }
        var lottery=new LocalPvfLotteryCatalog(resources);
        foreach(uint id in new uint[]{490709097,490709477})
        {
            var box=Box(id);
            var jars=box.Categories.SelectMany(c=>c.Rewards).Select(r=>r.TemplateId).ToArray();
            Check.Equal(11,jars.Distinct().Count());
            lottery.Prepare(jars);
            foreach(var category in box.Categories)
            foreach(var jar in category.Rewards)
            {
                var choice=LocalGiftBoxRules.Plan(account,Inventory(box.Template),74,[new(jar.TemplateId,0)],box,now,category.Index,category.SubIndex);
                var source=choice.Assets.Items.Single().Template;
                Check.Equal(jar.TemplateId,source.TemplateId);
                Check.True(lottery.FindLottery(jar.TemplateId)!=null,$"{jar.TemplateId}: {lottery.Unavailable.GetValueOrDefault(jar.TemplateId)}");
                var draw=LocalLotteryRules.Plan(account,Inventory(source),new(1,74),lottery,now,_=>0);
                Check.Equal(LocalItemKind.Equipment,draw.Rewards.Single().Template!.Kind);
            }
            Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,Inventory(box.Template),74,[new(490708575,0)],box,now));
        }
        return Task.CompletedTask;
    }
    private static string Definition(string type)=>"[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[stackable type]\n"+type+"\n[stack limit]\n1000\n[trade limit]\n1 `[account]`\n[usable period]\n30\n";
    private static Task Rules()
    {
        foreach(string type in new[]{"`[disguise]` 0","`[gold kaleido]` 0","`[upgrade limit cube]` 0","`[material]` 4"})
        {
            string text=Definition(type);var template=LocalPvfGiftItemTemplates.Parse(900101,false,text,Hash);
            Check.Equal(type=="`[material]` 4"?(ushort)121:(ushort)65,template.FirstBagSlot);
            Check.True(template.AccountAfterFirstTrade);Check.Equal(1000u,template.StackLimit);
            var grant=LocalGiftBoxRules.Grant(template,7,Now);Check.Equal(7u,grant.Count);
            Check.Equal(Now.AddDays(30).ToUnixTimeSeconds(),grant.Attributes.ExpiresAt!.Value);
            var item=new LocalItemAsset(Guid.NewGuid(),template,7,0,template.FirstBagSlot,grant.Attributes,grant.Raw119,[]);
            Check.True(LocalItemRules.OrdinaryNew(item));
            foreach(string altered in new[]{text.Replace("[minimum level]\n1","[minimum level]\n2"),text.Replace("`[all]`","`[swordman]`"),
                text+"[stack in account common item inventory]\n",text+"[packagable]\n1\n",text+"[create date]\n1\n",text+"[avatar type select]\n1\n",text+"[weekly delete item]\n9\n"})
                Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(900101,false,altered,Hash));
        }
        foreach(string type in new[]{"`[compass]` 0","`[random disguise]` 0","`[disguise]` 1","`[material]` 9","`[rune]` 0"})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(900101,false,Definition(type),Hash));
        // Material8 reaches the ordinary stack constructor (seal/cube family): material bag.
        Check.Equal((ushort)121,LocalPvfGiftItemTemplates.Parse(900101,false,Definition("`[material]` 8"),Hash).FirstBagSlot);
        foreach(uint id in new uint[]{3033,3034,3035,3036})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(id,false,Definition("`[material]` 4"),Hash));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        uint[] ids=[7494,7495,2683895,2683898,10012062,10013071,201,2681762,2681917,10007893];
        var catalog=new LocalPvfGiftBoxCatalog(resources);catalog.Prepare(ids);
        foreach(uint id in ids)
        {
            Check.True(catalog.Templates.TryGetValue(id,out var template),$"Intact source {id}: {catalog.UnavailableReasons.GetValueOrDefault(id)}");
            Check.Equal(id is 201 or 2681762 or 2681917?(ushort)121:(ushort)65,template!.FirstBagSlot);
            if(template.ResourceExpiration is {} expiry&&expiry<=Now.ToUnixTimeSeconds())
                Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Grant(template,1,Now));
            else {
                var grant=LocalGiftBoxRules.Grant(template,1,Now);
                Check.True(LocalItemRules.OrdinaryNew(new(Guid.NewGuid(),template,1,0,template.FirstBagSlot,grant.Attributes,grant.Raw119,[])));
            }
        }
        return Task.CompletedTask;
    }
    private static Task ActualRevivalCoinGift()
    {
        // Template 42 is the native 复活币 consumable; gift reward rows name item
        // templates, so every source that grants it hands out the same unusable
        // stackable while generic C2S30 item use is not implemented. A full
        // stackable scan found only 复活币 rewards referencing 42, so the
        // identity-based wallet credit (same policy as native template id1) is
        // narrower than a per-box list and covers every real source.
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var stackable=resources.ReadIndex("stackable",1<<20);
        string revivalText=resources.ReadText(stackable.Entries[42],1<<20);
        Check.True(Regex.IsMatch(revivalText,@"\[name\]\s*\r?\n\s*`复活币`"),"Template 42 must remain the revival coin item");
        Check.True(Regex.IsMatch(revivalText,@"\[stackable type\]\s*\r?\n\s*`\[waste\]`"),"Template 42 must remain a consumable stackable");
        uint[] ids=[490708568,490006988,490021775,490013880,763,7268];
        var catalog=new LocalPvfGiftBoxCatalog(resources);catalog.Prepare(ids);
        LocalGiftBoxDefinition Definition(uint id)
        {
            var definition=catalog.Get(id);
            Check.True(definition is not null,catalog.UnavailableReasons.GetValueOrDefault(id)??"available");
            return definition!;
        }
        LocalGiftBoxReward[] Rewards(uint id)=>Definition(id).RandomPools.SelectMany(pool=>pool.Entries).Select(entry=>entry.Reward).ToArray();
        // Pure revival coin sources: every entry is the native coin wallet, counts preserved.
        foreach(var (id,counts) in new (uint,uint[])[]{(490708568u,[2u,3u,4u,5u,6u]),(490006988u,[10u]),(490021775u,[1u,2u,3u,4u,5u])})
        {
            var rewards=Rewards(id);
            Check.True(rewards.All(reward=>reward.TemplateId==1&&reward.Template is null&&reward.Wallet is {} wallet&&wallet.Coin==reward.Count&&wallet.Gold==0));
            Check.True(rewards.Select(reward=>reward.Count).OrderBy(count=>count).SequenceEqual(counts));
        }
        // Mixed source: only the template42 rows become the coin wallet; every other
        // ordinary reward keeps its own template identity and no wallet credit.
        var mixed=Rewards(490013880);
        var coinRows=mixed.Where(reward=>reward.TemplateId==1).ToArray();
        Check.Equal(5,coinRows.Length);
        Check.True(coinRows.All(reward=>reward.Template is null&&reward.Wallet is {} wallet&&wallet.Coin==reward.Count));
        var ordinaryRows=mixed.Where(reward=>reward.TemplateId!=1).ToArray();
        Check.True(ordinaryRows.Length>0);
        Check.True(ordinaryRows.All(reward=>reward.Wallet is null));
        Check.True(ordinaryRows.Select(reward=>reward.TemplateId).ToHashSet().SetEquals(new uint[]{24,490013846,10158964}));
        // Non-target gift boxes never credit the wallet and retain the exact PVF rows.
        var plain763=Rewards(763);
        Check.True(plain763.All(reward=>reward.Wallet is null&&reward.TemplateId!=1));
        Check.True(plain763.Any(reward=>reward.TemplateId==24&&reward.Count==500));
        Check.True(plain763.Any(reward=>reward.TemplateId==15&&reward.Count==10));
        var galantis=Rewards(7268);
        Check.True(galantis.All(reward=>reward.Wallet is null&&reward.TemplateId!=1));
        Check.True(galantis.Any(reward=>reward.TemplateId==36&&reward.Count==2));
        return Task.CompletedTask;
    }    private static Task Cards()
    {
        string text=Definition("`[material expert job]` 1")+"[sub type]\n1\n[item category]\n`monster card`\n[/item category]\n[int data]\n0 61128\n[/int data]\n";
        var template=LocalPvfGiftItemTemplates.Parse(900102,false,text,Hash);
        VerifyCard(template);
        var grant=LocalGiftBoxRules.Grant(template,2,Now);
        Check.Equal(Now.AddDays(30).ToUnixTimeSeconds(),grant.Attributes.ExpiresAt!.Value);
        Check.True(template.AccountAfterFirstTrade);
        foreach(string altered in new[]{text.Replace("[sub type]\n1","[sub type]\n2"),text.Replace("[sub type]\n1\n",""),
            text.Replace("`monster card`","`monster card cannot bind`"),text.Replace("`monster card`","`monster card only upgrade material`"),
            text.Replace("`monster card`","`monster card` `extra`"),text.Replace("[minimum level]\n1","[minimum level]\n2"),
            text.Replace("`[all]`","`[swordman]`"),text.Replace("0 61128",""),text.Replace("0 61128","-1"),
            text.Replace("0 61128","2147483648"),text.Replace("0 61128","1 2 3"),text+"[int data]\n1\n[/int data]\n",
            text+"[action type]\n`[test]`\n",text+"[monster card id]\n1\n",text+"[card upgrade]\n1\n",
            text+"[attach type]\n`[trade limit]` 1\n",text+"[packagable]\n1\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(900102,false,altered,Hash));
        // Pinned cards must still use their exact existing resource contract.
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(10312955,false,text,Hash));
        return Task.CompletedTask;
    }
    private static void VerifyCard(LocalItemTemplate template)
    {
        Check.Equal((ushort)233,template.FirstBagSlot);Check.Equal((ushort)288,template.LastBagSlot);
        var grant=LocalGiftBoxRules.Grant(template,1,Now);
        Check.Equal((byte)0,grant.Attributes.EnchantUpgradeCount);
        Check.True(LocalItemRules.OrdinaryNew(new(Guid.NewGuid(),template,1,0,233,grant.Attributes,grant.Raw119,[])));
    }
    private static Task ActualCards()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalPvfGiftBoxCatalog(resources);
        uint[] ids=[3633,3634,3687,10159145,10159146];catalog.Prepare(ids);
        foreach(uint id in ids)
        {
            Check.True(catalog.Templates.TryGetValue(id,out var template),$"Card {id}: {catalog.UnavailableReasons.GetValueOrDefault(id)}");
            VerifyCard(template!);
        }
        catalog.Prepare([10313460,10313461]);
        foreach(uint id in new uint[]{10313460,10313461})
        {
            var box=catalog.Get(id)??throw new Exception($"Card book {id}: {catalog.UnavailableReasons.GetValueOrDefault(id)}");
            Check.True(box.RandomUse);Check.Equal(1,box.RandomPools.Length);
            var character=new LocalCharacter(1,0,"CARD",0,100,0,0,new CommerceIntegrationTests.Characters().Get(0)!.Stats,38,0,0,0,0,0,box.Template.ResourceHash);
            var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character,0);
            var grant=LocalGiftBoxRules.Grant(box.Template,1,Now);
            var source=new LocalItemAsset(Guid.NewGuid(),box.Template,1,0,65,grant.Attributes,grant.Raw119,[]);
            var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Items=[source]};
            ulong pick=0;
            foreach(var entry in box.RandomPools[0].Entries.Where(entry=>entry.Weight>0))
            {
                var plan=LocalGiftBoxRules.Plan(account,before,65,[],box,Now,random:_=>pick);
                LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets);
                var card=plan.Assets.Items.Single();Check.Equal(entry.Reward.TemplateId,card.Template.TemplateId);
                Check.Equal((ushort)233,card.Slot);Check.True(LocalItemRules.OrdinaryNew(card));
                Check.Equal((byte)0,card.Attributes.EnchantUpgradeCount);Check.True(card.Detail.IsEmpty);
                pick+=entry.Weight;
            }
        }
        return Task.CompletedTask;
    }
}
