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

    public Offer Resolve(LocalCharacter c, uint npc, uint shop, long item)
    {
        if (npc == 0 || shop == 0 || item is <= 0 or > uint.MaxValue)
            throw new InvalidDataException("Invalid NPC purchase identity");
        RequireNpcInCurrentArea(c, npc);
        return ResolveProduct(c.Job,npc,shop,item);
    }

    // Startup callers have already frozen and checked the scene placement.
    // This method still proves NPC role, shop binding, job category and price.
    public Offer ResolveProduct(byte job,uint npc,uint shop,long item)
    {
        if(npc==0||shop==0||item is <=0 or >uint.MaxValue)throw new InvalidDataException("Invalid NPC product identity");
        string npcScript = resources.Text(resources.Resolve("npc", npc));
        var roles = Regex.Matches(CommerceResourceTexts.Block(npcScript, "role"), @"`\[item shop\]`\s+(\d+)", RegexOptions.IgnoreCase);
        if (!roles.Any(m => uint.TryParse(m.Groups[1].Value, out uint id) && id == shop))
            throw new InvalidDataException("NPC does not own the requested shop");
        string script = resources.Text(resources.Resolve("itemshop", shop));
        if (OneInteger(CommerceResourceTexts.Section(script, "NPC")) != npc)
            throw new InvalidDataException("Shop NPC binding differs from current PVF");
        if (!ParseProducts(script, job).Contains(item))
            throw new InvalidDataException("Item is not offered in the character's shop category");
        string? path = resources.TryResolve("equipment", item);
        bool equipment = path != null;
        path ??= resources.Resolve("stackable", item);
        string definition = resources.Text(path);
        return new(item, GoldPrice(definition), equipment);
    }

    internal static long GoldPrice(string definition)
    {
        // A positive price alone must not bypass an exchange/limited-item rule.
        ValidatePurchaseRules(definition,false);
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
    private static void ValidatePurchaseRules(string definition,bool materials)
    {
        foreach (Match tag in Tags(definition))
        {
            string key = tag.Groups[1].Value.ToLowerInvariant();
            if(materials && key=="need material")continue;
            if (Regex.IsMatch(key, @"purchase|buy|currency|cash|cera|exchange|need material|trade price|coin price|price type|price unit|limit count|sell limit|one a day|usable period|expiration date"))
                throw new InvalidDataException("Special-currency or limited item purchase is not supported");
        }
    }

    private void RequireNpcInCurrentArea(LocalCharacter c, uint npc)
    {
        int town = checked((int)c.Town), area = checked((int)c.Area);
        if (town is < 0 or > byte.MaxValue || area is < 0 or > byte.MaxValue)
            throw new InvalidDataException("NPC purchase requires a valid current town area");
        string path = resources.Resolve("town", town), script = resources.Text(path);
        var candidates = Regex.Matches(script, @"(?ims)^\[area\]\s*(.*?)^\[/area\]")
            .Select(m => m.Groups[1].Value)
            .Where(body => Regex.IsMatch(body, @"^\s*" + area.ToString(CultureInfo.InvariantCulture) + @"\s+`", RegexOptions.CultureInvariant)).ToArray();
        if (candidates.Length != 1) throw new InvalidDataException("Ambiguous current PVF town area");
        string body = candidates[0];
        if (Regex.IsMatch(body, @"(?im)^\[(?:need quest|need quest or|except quest)\]")
            || OneInteger(CommerceResourceTexts.Section(body,"need level"))>c.Level)
            throw new InvalidDataException("NPC area permission is not satisfied");
        // Conditional area phases require the scene's proven phase resolver.
        if (Regex.IsMatch(body, @"(?im)^\[phase\]"))
            throw new InvalidDataException("Conditional NPC shop town phase is not supported");
        var map = Regex.Match(body, @"^\s*\d+\s+`([^`]+\.map)`", RegexOptions.IgnoreCase);
        if (!map.Success) throw new InvalidDataException("Current town area has no PVF map");
        string mapPath = map.Groups[1].Value.Replace('\\', '/');
        if (!mapPath.StartsWith("map/", StringComparison.OrdinalIgnoreCase)) mapPath = "map/" + mapPath;
        string block = CommerceResourceTexts.Block(resources.Text(mapPath), "NPC");
        int consumed = 0; bool present = false;
        foreach (Match row in Regex.Matches(block, @"\G\s*(\d+)\s+`\[(?:left|right)\]`\s+-?\d+\s+-?\d+\s+-?\d+", RegexOptions.IgnoreCase))
        {
            present |= uint.TryParse(row.Groups[1].Value, out uint id) && id == npc;
            consumed = row.Index + row.Length;
        }
        if (!string.IsNullOrWhiteSpace(block[consumed..]) || !present)
            throw new InvalidDataException("NPC is absent from the current town area or uses an unsupported placement rule");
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
