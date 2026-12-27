using System.Globalization;
using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;


namespace Serve100.Infrastructure.Resources;

// Network context fields are resolved by the
// handler; this owner receives explicit NPC and shop template identities.
internal sealed class LocalPvfNpcShopCatalog(CommerceResourceTexts resources)
{
    public sealed record Offer(long ItemId, long UnitPrice, bool Equipment);

    // Caller has already validated role, shop ownership and the parsed job item list.
    public Offer ReadProduct(long item)
    {
        if(item is <=0 or >uint.MaxValue)throw new InvalidDataException("Invalid NPC product identity");
        string? path = resources.TryResolve("equipment", item);
        bool equipment = path != null;
        path ??= resources.Resolve("stackable", item);
        string definition = resources.Text(path);
        if(equipment&&(item is 490016725 or 490016727))
            throw new InvalidDataException("Seria DPL products require their original stackable resource");
        return new(item, GoldPrice(definition,(uint)item), equipment);
    }

    internal static long GoldPrice(string definition,uint item=0)
    {
        // A positive price alone must not bypass an exchange/limited-item rule.
        bool dpl=item is 490016725 or 490016727;
        if(dpl)
        {
            var script=new GiftResourceScript(definition);
            if(script.Section("price")!="1"||script.Section("expiration date")!="`2030-11-30 06:00:00`")
                throw new InvalidDataException("Seria DPL purchase requires its one-gold price and frozen 2030 expiration");
        }
        ValidatePurchaseRules(definition,false,dpl);
        long price = OneInteger(CommerceResourceTexts.Section(definition, "price"));
        if (price is <= 0 or > uint.MaxValue)
            throw new InvalidDataException("Item has no supported positive ordinary gold price");
        return price;
    }

    internal static LocalNpcOffer DungeonOffer(uint item,string definition,bool equipment)
    {
        ValidatePurchaseRules(definition,true);
        string costs=CommerceResourceTexts.Section(definition,"need material").Trim();
        if(costs.Length==0)return new(item,checked((uint)GoldPrice(definition)),equipment);
        if(equipment)throw new InvalidDataException("Dungeon material equipment purchase is unsupported");
        string[] tokens=costs.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Length is not (2 or 4) || tokens.Any(t=>!uint.TryParse(t,NumberStyles.None,CultureInfo.InvariantCulture,out uint value) || value==0))
            throw new InvalidDataException("Dungeon shop material cost must contain one or two positive template/count pairs");
        var materials=tokens.Chunk(2).Select(pair=>new LocalNpcMaterialCost(uint.Parse(pair[0],CultureInfo.InvariantCulture),uint.Parse(pair[1],CultureInfo.InvariantCulture))).ToImmutableArray();
        if(materials.Select(m=>m.TemplateId).Distinct().Count()!=materials.Length || materials.Any(m=>m.TemplateId==item))
            throw new InvalidDataException("Dungeon shop material cost identities are unsupported");
        if(materials.Any(m=>m.TemplateId is 1 or 2))
            throw new InvalidDataException("Dungeon shop wallet costs require a wallet payment");
        string priceText=CommerceResourceTexts.Section(definition,"price").Trim();
        long price=priceText.Length==0?0:OneInteger(priceText);
        if(price is <0 or >uint.MaxValue)throw new InvalidDataException("Dungeon shop gold price is outside native range");
        return new(item,(uint)price,false){Materials=materials};
    }
    private static void ValidatePurchaseRules(string definition,bool materials,bool seriaDpl=false)
    {
        foreach (Match tag in Tags(definition))
        {
            string key = tag.Groups[1].Value.ToLowerInvariant();
            if(materials && key=="need material")continue;
            if(seriaDpl&&key=="expiration date")continue;
            // Deletion calendars belong to the full grant template. The matched
            // Oculus offers already freeze their weekly calendar separately;
            // rejecting it as a price rule would erase all eight potion offers.
            if (Regex.IsMatch(key, @"purchase|buy|currency|cash|cera|exchange|need material|trade price|coin price|price type|price unit|limit count|sell limit|one a day|usable period|expiration date"))
                throw new InvalidDataException("Special-currency or limited item purchase is not supported");
        }
    }

    public static HashSet<long> ParseProducts(string script,int job)=>ParseProducts(script,job,null);
    public HashSet<long> ReadShopProducts(string script,int job)=>ParseProducts(script,job,resources);
    internal static long[] Values(string text)=>GiftResourceScript.Numbers(text);
    // 商店脚本里列出的全部商品，不分页签和职业。
    internal static IEnumerable<uint> AllProducts(string script,CommerceResourceTexts? references)
    {
        var result=new HashSet<long>();
        AddLists(script,result,references);
        return result.Select(id=>(uint)id);
    }
    // 只用于按职业投影商品，未知字段和类型不影响读取。
    private static HashSet<long> ParseProducts(string script,int job,CommerceResourceTexts? references)
    {
        var result=new HashSet<long>();
        var hidden=Values(CommerceResourceTexts.Section(script,"hide tab list")).ToHashSet();
        int index=0;
        // 5B3EBF8 按原始页签序号隐藏页签。
        string visible=Regex.Replace(script,@"(?ims)^\[tab\]\s*(.*?)^\[/tab\]",tab=>hidden.Contains(index++)?"":tab.Value);
        const string categories=@"(?ims)^\[category entry\]\s*(.*?)^\[/category entry\]";
        foreach(Match entry in Regex.Matches(visible,categories))
        {
            string id=Regex.Match(entry.Value,@"(?im)^\[id\]\s*(\d+)").Groups[1].Value;
            if(id.Length==0||id==job.ToString(CultureInfo.InvariantCulture))AddLists(entry.Value,result,references);
        }
        AddLists(Regex.Replace(visible,categories,""),result,references);
        return result;
    }
    private static void AddLists(string body,HashSet<long> result,CommerceResourceTexts? references)
    {
        foreach(Match list in Regex.Matches(body,@"(?ims)^\[item list\]\s*(.*?)^\[/item list\]"))
        {
            long[] raw=Values(list.Groups[1].Value);
            // -1、-2 是客户端的占位和分组标记，不是商品。
            var values=raw.Where(id=>id is >0 and <=uint.MaxValue).ToList();
            int stride=values.Count==raw.Length&&references is not null&&MaterialCountPairs(values,references.Index("stackable"),
                references.Index("equipment"),references.OptionalText)?2:1;
            for(int i=0;i<values.Count;i+=stride)result.Add(values[i]);
        }
    }

    // Hunter Pon's card tab repeats each product's [need material] quantity
    // after its ID. A real product must never be suppressed as a price.
    internal static bool MaterialCountPairs(List<long> values,IReadOnlyDictionary<long,string> stackables,
        IReadOnlyDictionary<long,string> equipment,Func<string,string?> read)
    {
        if(values.Count<4||values.Count%2!=0)return false;
        long? currency=null;
        for(int i=0;i<values.Count;i+=2)
        {
            if(stackables.ContainsKey(values[i+1])||equipment.ContainsKey(values[i+1])
                ||!stackables.TryGetValue(values[i],out string? path))return false;
            try
            {
                if(read(path) is not {} product)return false;
                var cost=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(product,"need material"));
                if(cost.Length!=2||cost[0]<=0||cost[1]!=values[i+1]||currency!=null&&cost[0]!=currency
                    ||!stackables.ContainsKey(cost[0]))return false;
                currency=cost[0];
            }
            catch(InvalidDataException){return false;}
        }
        return true;
    }

    private static MatchCollection Tags(string script)
        => Regex.Matches(script, @"(?im)^[ \t]*\[([^/\]\r\n]+)\][ \t\r]*$", RegexOptions.CultureInvariant);

    private static long OneInteger(string value)
        => long.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long number) ? number
            : throw new InvalidDataException("PVF ordinary shop field must contain exactly one nonnegative integer");
}
