using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalPvfCashPackageCatalog
{
    internal static void BindAutumnGifts(CommerceResourceTexts resources,LocalPvfGiftBoxCatalog boxes,Dictionary<uint,LocalCashOffer> cash)
    {
        if(!cash.TryGetValue(LocalAutumnPurchaseGifts.Counter,out var source)||source.TemplateId!=490709585
            ||resources.OptionalText("event/chn_event/chn_buycountgiftsecond.evt") is not {} text)return;
        var products=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(text,"bonus event ipg"));
        if(products is not [106034,108749,108750]
            ||CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(text,"buy count gift type")) is not [0])return;
        var rows=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(text,"bonus item"));
        if(rows.Length<33||rows.Length%3!=0)throw new InvalidDataException("Autumn purchase gift list is incomplete");
        for(int i=0;i<rows.Length;i+=3)
        {
            int ordinal=i/3+1;
            if(rows[i]!=ordinal||rows[i+1]!=(ordinal<=10?490709641+ordinal:490709629)||rows[i+2]!=(ordinal<=10?1:100))
                throw new InvalidDataException("Autumn purchase gift tiers do not match the package event");
        }
        var ids=Enumerable.Range(0,11).Select(i=>(uint)rows[3*i+1]).ToArray();
        boxes.Prepare(ids);
        if(ids.Any(id=>!boxes.Templates.ContainsKey(id))||ids.Take(10).Any(id=>boxes.Get(id) is null))
            throw new InvalidDataException("Autumn purchase gift templates are unavailable");
        var gifts=new LocalAutumnPurchaseGifts(ids.Take(10).Select(id=>boxes.Templates[id]).ToImmutableArray(),
            boxes.Templates[ids[10]],(uint)rows[32],(uint)(rows.Length/3));
        // 仅附加到商店已核实的原价或用券商品。赠品表本身不授予购买资格。
        foreach(uint id in products.Select(n=>(uint)n))
            if(cash.TryGetValue(id,out var offer)&&offer.TemplateId==source.TemplateId&&offer.Count==1
                &&(id==source.Commodity||offer.OriginalCommodity==source.Commodity&&!offer.RequiredCouponTemplates.IsDefaultOrEmpty))
                cash[id]=offer with {AutumnGifts=gifts};
    }

    internal static IEnumerable<LocalCashOffer> Prepare(CommerceResourceTexts resources)
    {
        string script=resources.Text("etc/(r)cerashop.etc"),block=CommerceResourceTexts.Block(script,"package");
        if(string.IsNullOrWhiteSpace(block))yield break;
        var rows=Regex.Matches(block,@"\G\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+(\d+)\s+(\d+)\s+(-?\d+)\s+(-?\d+)\s+(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        if(rows.Count>4096 || !string.IsNullOrWhiteSpace(block[consumed..]))throw new InvalidDataException("Cash package catalog grammar is invalid");
        var coupons=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(resources.Text("etc/chn_coupon.etc"),"coupon"));
        var restrictions=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy restrict item"));
        var discounts=CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"discount list"));
        var bonus=CommerceResourceTexts.Numbers(resources.Text("etc/chn_cerashop_multibonus.etc"));
        if(coupons.Length%3!=0 || restrictions.Length%5!=0 || discounts.Length%2!=0)
            throw new InvalidDataException("Cash package supplemental policy grammar is invalid");
        var seen=new HashSet<uint>();
        foreach(Match row in rows)
        {
            uint Number(int i)=>uint.Parse(row.Groups[i].Value,NumberStyles.None,CultureInfo.InvariantCulture);
            uint commodity=Number(1),id=Number(2),price=Number(5);
            if(!seen.Add(commodity))throw new InvalidDataException("Cash package commodity is duplicated");
            if(Number(3)!=0 || Number(4)!=0 || price is 0 or >int.MaxValue || Number(6)!=2 || Number(7)!=0
                || row.Groups[8].Value!="-1" || row.Groups[9].Value!="-1" || Number(10)!=255
                || Enumerable.Range(0,coupons.Length/3).Any(i=>coupons[i*3+2]==commodity)
                || Enumerable.Range(0,discounts.Length/2).Any(i=>discounts[i*2]==commodity)
                || CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(script,"buy only cera point")).Contains(id)
                || bonus.Contains(commodity))continue;
            uint restriction=0,limit=0;bool supported=true;
            foreach(int i in Enumerable.Range(0,restrictions.Length/5).Where(i=>restrictions[i*5+1]==commodity))
            {
                // Native type101 is weekly and the last field selects the account owner.
                // Other periodic/event policies remain unavailable until their reset owner exists.
                if(commodity!=106036 || id!=490709749 || restrictions[i*5]!=310 || restrictions[i*5+2]!=101
                    || restrictions[i*5+3]!=1 || restrictions[i*5+4]!=1 || restriction!=0){supported=false;break;}
                restriction=310;limit=1;
            }
            if(!supported)continue;
            LocalCashOffer offer;
            try
            {
                string path=resources.Resolve("stackable",id);
                _=LocalPvfCashPackageTemplates.Parse(id,resources.Text(path),resources.Hash(path));
                offer=new(commodity,id,1,price){AccountRestriction=restriction,AccountLimit=limit};
            }
            catch(InvalidDataException){continue;}
            yield return offer;
        }
    }
}
