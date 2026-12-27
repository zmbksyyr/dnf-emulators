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
            // Deletion calendars belong to the full grant template. The matched
            // Oculus offers already freeze their weekly calendar separately;
            // rejecting it as a price rule would erase all eight potion offers.
            if (Regex.IsMatch(key, @"purchase|buy|currency|cash|cera|exchange|need material|trade price|coin price|price type|price unit|limit count|sell limit|one a day|usable period|expiration date"))
                throw new InvalidDataException("Special-currency or limited item purchase is not supported");
        }
    }

    public static HashSet<long> ParseProducts(string script,int job)=>ParseProducts(script,job,null);
    public HashSet<long> ReadShopProducts(string script,int job)=>ParseProducts(script,job,resources);
    private static HashSet<long> ParseProducts(string script,int job,CommerceResourceTexts? references)
    {
        // Closed grammar: hidden exchange, limits and event conditions cannot
        // disappear merely because their item IDs are also plain integers.
        string[] allowed = ["npc", "type", "sell info", "use category", "tab", "category entry", "id", "item list", "message",
            "show inventory item on itemshop","show account common inventory item on itemshop","hide tab list",
            // 只标出买到后不能交易、不能退货的商品，不改变价格和购买条件。
            "not trade items","not refundable items"];
        foreach (Match tag in Tags(script))
            if (!allowed.Contains(tag.Groups[1].Value, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("Shop contains unsupported pricing, currency, limit or activation rules");
        string type = CommerceResourceTexts.Section(script, "type").Trim();
        if (type is not ("`[weapon shop]`" or "`[equipment shop]`" or "`[etc shop]`"))
            throw new InvalidDataException("Shop is not an ordinary gold shop");
        var sections=Regex.Matches(script,@"(?ims)^\[sell info\]\s*(.*?)^\[/sell info\]");
        if(sections.Count==0)throw new InvalidDataException("Shop sell list is missing");
        if(sections.Count!=1)throw new InvalidDataException("Multiple shop sell-info blocks require their complete native filtering contract");
        var sourceFields=new GiftResourceScript(script).Fields;
        // Reject broken page boundaries before applying hidden indices. A
        // malformed item list inside one job entry still grants no products;
        // it must not close the other complete job pages (actual shop43).
        string[] containers=["sell info","tab"];
        var scopes=new Stack<string>();
        foreach(var field in sourceFields)
        {
            string name=field.Name.ToLowerInvariant();
            if(containers.Contains(name))scopes.Push(name);
            else if(name.StartsWith('/')&&containers.Contains(name[1..])
                &&(scopes.Count==0||scopes.Pop()!=name[1..]))
                throw new InvalidDataException("Shop list scopes are unmatched or crossed");
        }
        if(scopes.Count!=0)throw new InvalidDataException("Shop list scope is incomplete");
        if(sourceFields.Count(field=>field.Name.Equals("sell info",StringComparison.OrdinalIgnoreCase))!=sections.Count
            ||sourceFields.Count(field=>field.Name.Equals("/sell info",StringComparison.OrdinalIgnoreCase))!=sections.Count)
            throw new InvalidDataException("Shop sell list has unmatched boundaries");
        var result = new HashSet<long>();
        // Displayed balances are not payment definitions. Costs come from each
        // product's complete [need material] / [price] acquisition contract.
        foreach(string display in new[]{"show inventory item on itemshop","show account common inventory item on itemshop"})
        {
            string value=CommerceResourceTexts.Section(script,display).Trim();
            if(value.Length!=0&&GiftResourceScript.Integers(value).Any(id=>id==0))
                throw new InvalidDataException("Shop displayed currency list contains an invalid identity");
        }
        const string tabs=@"(?ims)^\[tab\]\s*(.*?)^\[/tab\]";
        var hidden=GiftResourceScript.Integers(CommerceResourceTexts.Section(script,"hide tab list").Trim(),allowEmpty:true).ToHashSet();
        uint sourceIndex=0;
        foreach(Match section in sections)
        {
            string sell=section.Groups[1].Value;
            string outsideTabs=Regex.Replace(sell,tabs,"");
            string inherited=Selector(outsideTabs,"");
            AddBody(outsideTabs,inherited);
            foreach(Match tab in Regex.Matches(sell,tabs))
            {
                // 5B3EBF8 assigns the original map-size key; 2FB9404 compares
                // that zero-based source key before copying/renumbering tabs.
                if(!hidden.Contains(sourceIndex))AddBody(tab.Groups[1].Value,inherited);
                sourceIndex++;
            }
        }
        if(hidden.Any(index=>index>=sourceIndex))throw new InvalidDataException("Hidden tab index has no source tab");
        return result;

        string Selector(string body,string inheritedSelector)
        {
            var selectors=Regex.Matches(body,@"(?im)^\[use category\][ \t]*\r?\n([^\r\n]*)")
                .Select(match=>match.Groups[1].Value.Trim()).Distinct(StringComparer.Ordinal).ToArray();
            if(selectors.Length>1)throw new InvalidDataException("Shop contains conflicting category selectors");
            string selected=selectors.FirstOrDefault()??inheritedSelector;
            if(selected is not ("" or "`basic job`"))throw new InvalidDataException("Unsupported NPC shop category selector");
            return selected;
        }

        void AddBody(string body,string inheritedSelector)
        {
            const string categories=@"(?ims)^\[category entry\]\s*(.*?)^\[/category entry\]";
            string flat=Regex.Replace(body,categories,"");
            string selector=Selector(flat,inheritedSelector);
            var entries=Regex.Matches(body,categories);
            if(entries.Count!=0&&selector!="`basic job`")throw new InvalidDataException("NPC shop categories have no supported selector");
            foreach(Match entry in entries)
                if(OneInteger(CommerceResourceTexts.Section(entry.Groups[1].Value,"id"))==job)AddLists(entry.Groups[1].Value);
            // Basic-job shops can also have unconditioned products, either in
            // flat tabs or next to categorized entries. Never union other jobs.
            AddLists(flat);
        }

        void AddLists(string body)
        {
            foreach (Match list in Regex.Matches(body, @"(?ims)^\[item list\]\s*(.*?)^\[/item list\]"))
            {
                var values=new List<long>();
                bool plain=true;
                foreach (string token in list.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                {
                    // Native 2FB8BA1/2FB9D60 skip -1; -2 advances only the
                    // display group. Neither marker names a purchasable item.
                    if(token is "-1" or "-2"){plain=false;continue;}
                    if (!long.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id is <= 0 or > uint.MaxValue)
                        throw new InvalidDataException("Shop item list is not a plain template-ID whitelist");
                    values.Add(id);
                }
                int stride=plain&&references is not null&&MaterialCountPairs(values,references.Index("stackable"),
                    references.Index("equipment"),references.OptionalText)?2:1;
                for(int i=0;i<values.Count;i+=stride)result.Add(values[i]);
            }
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
