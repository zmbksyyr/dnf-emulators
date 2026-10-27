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
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual gift intact disguise quality cube and material rewards retain complete acquisition",Actual);
        yield return("Actual gift fresh monster cards retain resource identity and ordinary professional slots",ActualCards);
        yield return("Actual revival coin gift credits the native coin wallet instead of template 42",ActualRevivalCoinGift);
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
        foreach(string type in new[]{"`[compass]` 0","`[random disguise]` 0","`[disguise]` 1","`[material]` 8"})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(900101,false,Definition(type),Hash));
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
        // 490708568 is the native revival-coin gift box: [booster] 0 with a [cera]
        // pool naming template42 for counts 2..6. Generic C2S30 item use is not
        // implemented, so the parser must credit the native coin wallet instead of
        // handing out a permanently unusable item (same policy as template id1).
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalPvfGiftBoxCatalog(resources);
        catalog.Prepare([490708568u]);
        var definition=catalog.Get(490708568u);
        Check.True(definition is not null,catalog.UnavailableReasons.GetValueOrDefault(490708568u)??"available");
        Check.True(definition!.RandomUse);
        Check.Equal(1,definition.RandomPools.Length);
        var entries=definition.RandomPools[0].Entries;
        Check.Equal(5,entries.Length);
        Check.True(entries.All(entry=>entry.Reward.TemplateId==1&&entry.Reward.Template is null));
        Check.True(entries.All(entry=>entry.Reward.Count is >=2 and <=6));
        Check.True(entries.All(entry=>entry.Reward.Wallet is {} wallet&&wallet.Coin==entry.Reward.Count));
        return Task.CompletedTask;
    }
    private static Task Cards()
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
