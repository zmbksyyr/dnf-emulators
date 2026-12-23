using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalPremiumCatalog
{
    internal static void RequireOverequipList(string text)
    {
        const string expected="2 `[weapon]` `[support weapon]` 6 `[coat]` `[shoulder]` `[pants]` `[shoes]` `[waist]` `[title name]` 3 `[amulet]` `[wrist]` `[ring]` 9 `[hat avatar]` `[hair avatar]` `[face avatar]` `[coat avatar]` `[pants avatar]` `[shoes avatar]` `[breast avatar]` `[waist avatar]` `[skin avatar]` 3 `[support]` `[magic stone]` `[earring]`";
        string list=Regex.Replace(CommerceResourceTexts.Block(text,"overequip list").Trim(),@"\s+"," ",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(list!=expected)throw new InvalidDataException("Conqueror equipment categories differ from the verified wearable slots");
    }
    internal static ImmutableArray<LocalCashOffer> Prepare(CommerceResourceTexts resources)
        =>PrepareOne(resources,LocalPremiumRules.Conqueror).AddRange(PrepareOne(resources,LocalPremiumRules.SkillMaster))
            .AddRange(PrepareOne(resources,LocalPremiumRules.Crystal)).AddRange(PrepareOne(resources,LocalPremiumRules.Growth))
            .AddRange(LocalCharacterServiceCatalog.Prepare(resources)).AddRange(PreparePrivilege(resources));
    // 优享礼遇单独放在 [privilege service] 分区：数量列为 0，第四列是 30 天期限。
    private static ImmutableArray<LocalCashOffer> PreparePrivilege(CommerceResourceTexts resources)
    {
        string block=CommerceResourceTexts.Block(resources.Text("etc/(r)cerashop.etc"),"privilege service");
        var row=Regex.Match(block,$@"(?<!\d){LocalPrivilegeRules.Commodity}\s+{LocalPrivilegeRules.TemplateId}\s+0\s+30\s+0\s+{LocalPrivilegeRules.Price}\s+`",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        return row.Success?[LocalPrivilegeRules.Offer]:[];
    }
    private static ImmutableArray<LocalCashOffer> PrepareOne(CommerceResourceTexts resources,byte premiumType)
    {
        var (commodity,template,gold,hash)=premiumType switch
        {
            LocalPremiumRules.Conqueror=>(LocalPremiumRules.Commodity,LocalPremiumRules.TemplateId,LocalPremiumRules.Gold,LocalPremiumRules.SourceHash),
            LocalPremiumRules.SkillMaster=>(LocalPremiumRules.SkillMasterCommodity,LocalPremiumRules.SkillMasterTemplateId,LocalPremiumRules.SkillMasterGold,LocalPremiumRules.SkillMasterSourceHash),
            LocalPremiumRules.Crystal=>(LocalPremiumRules.CrystalCommodity,LocalPremiumRules.CrystalTemplateId,LocalPremiumRules.CrystalGold,LocalPremiumRules.CrystalSourceHash),
            LocalPremiumRules.Growth=>(LocalPremiumRules.GrowthCommodity,LocalPremiumRules.GrowthTemplateId,LocalPremiumRules.GrowthGold,LocalPremiumRules.GrowthSourceHash),
            _=>throw new InvalidDataException("Unsupported premium catalog type")
        };
        string shop=resources.Text("etc/(r)cerashop.etc");
        string premium=CommerceResourceTexts.Block(shop,"premium");
        var row=Regex.Matches(premium,$@"(?<!\d){commodity}\s+{template}\s+1\s+{gold}\s+0\s+0\s+`[^`]*`\s+0\s+0(?=\s|$)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(row.Count==0)return [];
        if(row.Count!=1)throw new InvalidDataException("Duplicate verified premium SKU");
        if(premiumType==LocalPremiumRules.Crystal)LocalCrystalContractResources.Require(resources);
        var text=resources.Text("etc/premiumlist_new.etc");
        if(premiumType==LocalPremiumRules.Conqueror)RequireOverequipList(text);
        var types=Regex.Matches(text,@"(?s)\[type\]\s*(\d+)\s*(.*?)(?=\[type\]|\z)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        var type=types.Cast<Match>().Where(m=>m.Groups[1].Value==premiumType.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        if(type.Length!=1)throw new InvalidDataException("Premium type is absent or ambiguous");
        var part=type[0].Groups[2].Value;
        if((premiumType==LocalPremiumRules.SkillMaster&&CommerceResourceTexts.Section(part,"over skill").Trim()!="5"
                ||premiumType==LocalPremiumRules.Growth&&CommerceResourceTexts.Section(part,"bonus exp").Trim()!="20"
                ||premiumType==LocalPremiumRules.Conqueror&&CommerceResourceTexts.Section(part,"over equipinfo").Trim()!="5 1 10 2 10 3 10 4 10 5 10")
            ||!Regex.IsMatch(part,$@"\[item\]\s*{template}\s*\[term\]\s*7\s*\[/term\]\s*\[/item\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
            throw new InvalidDataException("Premium entitlement or source duration differs from the verified family");
        var exclusions=new[]{("buy restrict item",commodity),("discount list",commodity),
            ("buy only cera point",template),("buy only cera",template),
            ("not stackable buy",template),("not stackable buy",commodity),
            ("specific product mileage",commodity),("return user buy restrict code",commodity)};
        if(exclusions.Any(p=>CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,p.Item1)).Contains(p.Item2))
            ||CommerceResourceTexts.Numbers(resources.Text("etc/chn_cerashop_multibonus.etc")).Contains(commodity)
            ||CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.Text("etc/chn_coupon.etc"),"coupon")).Contains(commodity))
            throw new InvalidDataException("Premium SKU has unimplemented supplemental purchase policy");
        string path=resources.Resolve("stackable",template);
        if(!ResourcePins.Matches(resources.Hash(path),hash,path))throw new InvalidDataException("Premium source differs from the pinned 100 PVF item");
        return [new(commodity,template,1,0){Gold=gold,Premium=new(premiumType,LocalPremiumRules.Duration,hash)}];
    }
    // The shop activates the four verified rewards immediately. Boxes obtained as
    // inventory items still retain their own daily deletion and C160 handling.
    internal static LocalCashOffer? PrepareKing(CommerceResourceTexts resources,LocalPvfGiftBoxCatalog gifts)
    {
        var offer=LocalPremiumRules.KingOffer;
        string shop=resources.Text("etc/(r)cerashop.etc");
        if(Regex.Matches(CommerceResourceTexts.Block(shop,"premium"),@"(?<!\d)105773\s+490706836\s+1\s+1500000\s+0\s+0\s+`3天`\s+0\s+0(?=\s|$)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)).Count!=1)return null;
        var limits=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"buy restrict item"));
        if(limits.Length%5!=0||!limits.Chunk(5).Where(row=>row[1]==offer.Commodity||row[0]==offer.AccountRestriction)
            .SelectMany(row=>row).SequenceEqual(new double[]{145,105773,101,1,1}))return null;
        foreach(string key in new[]{"discount list","buy only cera point","buy only cera","not stackable buy","specific product mileage","return user buy restrict code"})
            if(CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,key)).Any(id=>id==offer.TemplateId||id==offer.Commodity))return null;
        if(CommerceResourceTexts.Numbers(resources.Text("etc/chn_cerashop_multibonus.etc")).Contains(offer.Commodity)
            ||CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.Text("etc/chn_coupon.etc"),"coupon")).Contains(offer.Commodity)
            ||resources.Hash(resources.Resolve("stackable",offer.TemplateId))!=LocalPremiumRules.KingSourceHash)return null;
        gifts.Prepare([offer.TemplateId]);
        if(gifts.Get(offer.TemplateId) is not {Template:{DailyDeletion:true,PvfGiftItem:true},RandomUse:true,RequestOpcode:160,RandomPools.Length:4} box)return null;
        uint[] ids=[44,31,10000388,2660409];
        byte[] types=[LocalPremiumRules.SkillMaster,LocalPremiumRules.Conqueror,LocalPremiumRules.Crystal,LocalPremiumRules.Growth];
        for(int i=0;i<ids.Length;i++)
        {
            var entries=box.RandomPools[i].Entries;
            if(box.RandomPools[i].DrawCount!=1||entries.Length!=1||entries[0].Weight!=1000||entries[0].Reward.TemplateId!=ids[i]||entries[0].Reward.Count!=1
                ||entries[0].Reward.Template is null||!string.IsNullOrEmpty(entries[0].Reward.UnavailableReason)
                ||!LocalContractRegistry.TryGet(ids[i],out var contract)||contract!=new LocalContractRegistry.ContractGrant(types[i],3))return null;
        }
        return offer;
    }
}
