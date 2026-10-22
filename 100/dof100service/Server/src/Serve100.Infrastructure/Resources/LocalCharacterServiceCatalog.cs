using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;
internal static class LocalCharacterServiceCatalog
{
    internal static ImmutableArray<LocalCashOffer> Prepare(CommerceResourceTexts resources)
        =>PrepareOne(resources,6).AddRange(PrepareOne(resources,7)).AddRange(PrepareOne(resources,3)).AddRange(PrepareOne(resources,4));
    private static ImmutableArray<LocalCashOffer> PrepareOne(CommerceResourceTexts resources,byte slot)
    {
        bool fastJar=slot==7,sevenBuff=slot==3,recovery=slot==4;
        uint commodity=recovery?LocalHpMpRecoveryService.Commodity:sevenBuff?LocalSevenBuffService.Commodity:fastJar?LocalFastJarService.Commodity:LocalCharacterServiceRules.AutoRepairCommodity;
        uint template=recovery?LocalHpMpRecoveryService.Template:sevenBuff?LocalSevenBuffService.Template:fastJar?LocalFastJarService.Template:LocalCharacterServiceRules.AutoRepairTemplate;
        uint price=recovery?LocalHpMpRecoveryService.Price:sevenBuff?LocalSevenBuffService.Price:fastJar?LocalFastJarService.Price:LocalCharacterServiceRules.AutoRepairPrice;
        byte purchaseType=recovery?LocalHpMpRecoveryService.PurchaseType:sevenBuff?LocalSevenBuffService.PurchaseType:fastJar?LocalFastJarService.PurchaseType:LocalCharacterServiceRules.AutoRepairPurchaseType;
        string hash=recovery?LocalHpMpRecoveryService.SourceHash:sevenBuff?LocalSevenBuffService.SourceHash:fastJar?LocalFastJarService.SourceHash:LocalCharacterServiceRules.AutoRepairHash;
        string shop=resources.Text("etc/(r)cerashop.etc");
        string block=CommerceResourceTexts.Block(shop,"selectable character premium");
        var rows=Regex.Matches(block,$@"(?<!\d){commodity}\s+{template}\s+{slot}\s+7\s+0\s+{price}\s+`[^`]*`\s+0\s+-1(?=\s|$)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(rows.Count==0)return [];
        if(rows.Count!=1)throw new InvalidDataException("Character service SKU is duplicated");
        string path=resources.Resolve("stackable",template);
        double[] expectedParameters=sevenBuff?[364,10,5,5,0,5,5,0,5,5,0,5,5,0,1,5,0,1,5,0,1,5,0]:[364,recovery?1:fastJar?60:6];
        if(resources.Hash(path)!=hash
            ||!CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.Text("etc/chn_characpremium.etc"),recovery?"recovery_hp_mp":sevenBuff?"buff_service":fastJar?"lottery_fastbreak":"auto_repair")).SequenceEqual(expectedParameters))
            throw new InvalidDataException("Character service source or native configuration differs from verified PVF");
        var mileage=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,"specific product mileage"));
        if(mileage.Length%2!=0)throw new InvalidDataException("Specific mileage rows must be complete pairs");
        var awards=Enumerable.Range(0,mileage.Length/2).Where(i=>mileage[i*2]==commodity)
            .Select(i=>mileage[i*2+1]).ToArray();
        if(awards.Length!=1||awards[0]!=2)throw new InvalidDataException("Character service mileage source differs from verified PVF");
        // The current N108 configuration excludes266, so native04CF2250 awards
        // exactly0. An active event must not silently omit its wallet service.
        if(LocalServerActivities.Current.Contains(LocalServerActivities.MileageEvent))return [];
        _=LocalServerActivities.InactivePurchaseMileage(2,LocalServerActivities.Current);
        foreach(string tag in new[]{"buy restrict item","discount list","not stackable buy","return user buy restrict code"})
            if(CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,tag)).Contains(commodity))
                throw new InvalidDataException("Character service SKU requires an additional purchase owner");
        foreach(string tag in new[]{"buy only cera point","buy only cera","not stackable buy"})
            if(CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(shop,tag)).Contains(template))
                throw new InvalidDataException("Character service payment category changed");
        if(CommerceResourceTexts.Numbers(resources.Text("etc/chn_cerashop_multibonus.etc")).Contains(commodity)
            ||CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.Text("etc/chn_coupon.etc"),"coupon")).Contains(commodity))
            throw new InvalidDataException("Character service SKU has an unimplemented supplemental purchase policy");
        return [new(commodity,template,1,price)
            {Premium=new(purchaseType,LocalPremiumRules.Duration,hash)}];
    }
}
