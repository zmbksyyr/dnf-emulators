using System.Globalization;
using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;


namespace Serve100.Infrastructure.Resources;

// Ordinary gold commerce only. Network context fields are resolved by the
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
        // This is the matched Delilah product, outside the native event-cost
        // modifier list. Other material products need their own price evidence.
        if(item!=2600655 || materials.Length!=1 || materials[0]!=new LocalNpcMaterialCost(3037,20))
            throw new InvalidDataException("Dungeon material product has no matched native cost evidence");
        string priceText=CommerceResourceTexts.Section(definition,"price").Trim();
        long price=priceText.Length==0?0:OneInteger(priceText);
        if(price>uint.MaxValue)throw new InvalidDataException("Dungeon shop gold price is outside native range");
        return new(item,(uint)price,false){Materials=materials};
    }
    private static void ValidatePurchaseRules(string definition,bool materials,bool seriaDpl=false)
    {
        foreach (Match tag in Tags(definition))
        {
            string key = tag.Groups[1].Value.ToLowerInvariant();
            if(materials && key=="need material")continue;
            if(seriaDpl&&key=="expiration date")continue;
            if (Regex.IsMatch(key, @"purchase|buy|currency|cash|cera|exchange|need material|trade price|coin price|price type|price unit|limit count|sell limit|one a day|usable period|expiration date"))
                throw new InvalidDataException("Special-currency or limited item purchase is not supported");
        }
    }

    public static HashSet<long> ParseProducts(string script, int job)
    {
        // Closed grammar: hidden exchange, limits and event conditions cannot
        // disappear merely because their item IDs are also plain integers.
        string[] allowed = ["npc", "type", "sell info", "use category", "tab", "category entry", "id", "item list", "message"];
        foreach (Match tag in Tags(script))
            if (!allowed.Contains(tag.Groups[1].Value, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("Shop contains unsupported pricing, currency, limit or activation rules");
        string type = CommerceResourceTexts.Section(script, "type").Trim();
        if (type is not ("`[weapon shop]`" or "`[equipment shop]`" or "`[etc shop]`"))
            throw new InvalidDataException("Shop is not an ordinary gold shop");
        string sell = CommerceResourceTexts.Block(script, "sell info");
        if (sell.Length == 0) throw new InvalidDataException("Shop sell list is missing");
        var result = new HashSet<long>();
        bool categories = Regex.IsMatch(sell, @"(?im)^\[category entry\]");
        string use = CommerceResourceTexts.Section(sell, "use category").Trim();
        if (categories)
        {
            if (use != "`basic job`") throw new InvalidDataException("Unsupported NPC shop category selector");
            foreach (Match entry in Regex.Matches(sell, @"(?ims)^\[category entry\]\s*(.*?)^\[/category entry\]"))
            {
                string body = entry.Groups[1].Value;
                if (OneInteger(CommerceResourceTexts.Section(body, "id")) == job) AddLists(body);
            }
        }
        else
        {
            if (use.Length != 0) throw new InvalidDataException("Shop category selector has no category entries");
            AddLists(sell);
        }
        return result;

        void AddLists(string body)
        {
            foreach (Match list in Regex.Matches(body, @"(?ims)^\[item list\]\s*(.*?)^\[/item list\]"))
                foreach (string token in list.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!long.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id is <= 0 or > uint.MaxValue)
                        throw new InvalidDataException("Shop item list is not a plain template-ID whitelist");
                    result.Add(id);
                }
        }
    }

    private static MatchCollection Tags(string script)
        => Regex.Matches(script, @"(?im)^[ \t]*\[([^/\]\r\n]+)\][ \t\r]*$", RegexOptions.CultureInvariant);

    private static long OneInteger(string value)
        => long.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long number) ? number
            : throw new InvalidDataException("PVF ordinary shop field must contain exactly one nonnegative integer");
}
