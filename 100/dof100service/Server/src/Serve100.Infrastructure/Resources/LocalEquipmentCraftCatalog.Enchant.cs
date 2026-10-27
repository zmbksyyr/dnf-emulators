using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog
{
    private readonly object _enchantGate=new();
    private ImmutableDictionary<uint,LocalEquipmentEnchantDefinition> _enchants=ImmutableDictionary<uint,LocalEquipmentEnchantDefinition>.Empty;
    public LocalEquipmentEnchantDefinition? FindEnchant(uint bead)
    {
        if(_enchants.TryGetValue(bead,out var found))return found;
        // Beads can enter the inventory after startup (mail, drops). Resolve the
        // single missing bead on demand so the frozen catalog still owns the read.
        lock(_enchantGate)
        {
            try{PrepareEnchant([bead]);}
            catch(IOException){return null;}
            return _enchants.GetValueOrDefault(bead);
        }
    }

    // Preparation owns PVF access. A card is a dependency of a bead, not a usable bead itself.
    public int PrepareEnchant(IEnumerable<uint> beadIds)
    {
        lock(_enchantGate)
        {
            var next=_enchants.ToBuilder();
            foreach(uint id in beadIds.Distinct())
            {
                if(next.ContainsKey(id))continue;
                string? path=_resources.TryResolve("stackable",id);if(path is null)continue;
                string bead=_resources.Text(path);
                if(!new GiftResourceScript(bead).Fields.Any(f=>f.Name=="stackable type"&&f.Value=="`[enchant waste]` 0"))continue;
                try
                {
                    uint card=EnchantCardIdentity(bead);
                    string? cardPath=_resources.TryResolve("stackable",card);if(cardPath is null)continue;
                    next.Add(id,ParseEnchant(id,bead,_resources.Hash(path),_resources.Text(cardPath),_resources.Hash(cardPath)));
                }
                catch(InvalidDataException){/* Unsupported or ambiguous resources never become craft permissions. */}
            }
            _enchants=next.ToImmutable();return _enchants.Count;
        }
    }

    public static LocalEquipmentEnchantDefinition ParseEnchant(uint id,string bead,string beadHash,string card,string cardHash)
    {
        EnchantRequire(id is >0 and <=int.MaxValue && EnchantHash(beadHash) && EnchantHash(cardHash),"resource identity");
        EnchantRequire(CommerceResourceTexts.Section(bead,"stackable type").Trim()=="`[enchant waste]` 0","bead family");
        // Other level/job policies and additional use actions need their own confirmed command contract.
        EnchantRequire(CommerceResourceTexts.Section(bead,"minimum level").Trim() is "" or "1"
            && CommerceResourceTexts.Section(bead,"maximum level").Trim().Length==0
            && CommerceResourceTexts.Section(bead,"usable job").Trim()=="`[all]`","bead use qualification");
        var allowedFields=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "name","explain","flavor text","grade","rarity","usable job","/usable job","minimum level",
            "weight","price","sell price","cool time","icon","field image","stackable type","item group name",
            "move wav","monster card id","/monster card id","enchant index","/enchant index","trade limit",
            "attach type","stack limit","expert type","target item id","/target item id",
            "bead limited usable item","/bead limited usable item","expiration date"
        };
        foreach(Match field in Regex.Matches(bead,@"(?m)^\[([^\]\r\n]+)\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
            EnchantRequire(allowedFields.Contains(field.Groups[1].Value),"unsupported bead action or restriction");
        uint cardId=EnchantCardIdentity(bead);
        EnchantRequire(CommerceResourceTexts.Section(card,"stackable type").Trim()=="`[material expert job]` 1","card family");
        string[] category=EnchantStrings(CommerceResourceTexts.Section(card,"item category"));
        EnchantRequire(category.Length==1 && (category[0].Equals("monster card",StringComparison.OrdinalIgnoreCase)
            || category[0].StartsWith("monster card ",StringComparison.OrdinalIgnoreCase)),"card category");
        string[] strings=EnchantStrings(CommerceResourceTexts.Section(card,"string data"));
        EnchantRequire(strings.Length>=2 && strings[0].Length>0,"card equipment types absent");
        string[] types=strings.Skip(1).Select(x=>x.ToLowerInvariant()).ToArray();
        string[] supported=["[weapon]","[title name]","[coat]","[shoulder]","[pants]","[waist]","[shoes]",
            "[amulet]","[wrist]","[ring]","[support]","[magic stone]","[earring]"];
        EnchantRequire(types.Distinct(StringComparer.OrdinalIgnoreCase).Count()==types.Length
            && types.All(x=>supported.Contains(x,StringComparer.OrdinalIgnoreCase)),"card equipment types unsupported");
        return new(id,cardId,EnchantLevels(card),types.ToImmutableArray(),
            EnchantItemIds(bead,"target item id"),EnchantItemIds(bead,"bead limited usable item"),beadHash,cardHash);
    }

    private static uint EnchantCardIdentity(string bead)
    {
        string explicitId=CommerceResourceTexts.Section(bead,"monster card id").Trim();
        string fallbackId=CommerceResourceTexts.Section(bead,"enchant index").Trim();
        // A vector or two competing sources must not be turned into a random/first-card bead.
        EnchantRequire(explicitId.Length==0 || fallbackId.Length==0,"ambiguous bead card identity");
        string source=explicitId.Length>0?explicitId:fallbackId;
        EnchantRequire(uint.TryParse(source,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)
            && id is >0 and <=int.MaxValue,"single bead card identity absent");return id;
    }
    private static ImmutableArray<uint> EnchantItemIds(string text,string tag)
    {
        string section=CommerceResourceTexts.Section(text,tag);
        if(string.IsNullOrWhiteSpace(section))return [];
        var ids=section.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(x=>
        {
            EnchantRequire(uint.TryParse(x,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)
                && id is >0 and <=int.MaxValue,"invalid bead target identity");return id;
        }).ToImmutableArray();
        EnchantRequire(ids.Distinct().Count()==ids.Length,"duplicate bead target identity");return ids;
    }
    private static ImmutableArray<byte> EnchantLevels(string card)
    {
        var fields=Regex.Matches(card,@"(?m)^\[([^\]\r\n]+)\][ \t]*(?:\r?\n|$)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        var levels=ImmutableArray.CreateBuilder<byte>();bool table=false,index=false,seen=false;
        for(int i=0;i<fields.Count;i++)
        {
            string tag=fields[i].Groups[1].Value;
            int at=fields[i].Index+fields[i].Length;
            string value=card[at..(i+1<fields.Count?fields[i+1].Index:card.Length)].Trim();
            if(tag=="enchant table")
            { EnchantRequire(!table&&!seen&&value.Length==0,"nested or duplicate enchant table");table=true;seen=true; }
            else if(tag=="/enchant table")
            { EnchantRequire(table&&!index&&value.Length==0,"unmatched enchant table");table=false; }
            else if(tag=="enchant index" && table)
            {
                EnchantRequire(!index && byte.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out _),"invalid enchant index");
                byte level=byte.Parse(value,CultureInfo.InvariantCulture);
                EnchantRequire(!levels.Contains(level),"duplicate enchant index");levels.Add(level);index=true;
            }
            else if(tag=="/enchant index" && table)
            { EnchantRequire(index&&value.Length==0,"unmatched enchant index");index=false; }
        }
        EnchantRequire(!table&&!index&&(!seen||levels.Count>0),"incomplete enchant table");
        return seen?levels.Order().ToImmutableArray():[0];
    }
    private static string[] EnchantStrings(string text)
    {
        var matches=Regex.Matches(text,@"\G\s*`([^`\r\n]+)`",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int end=matches.Count==0?0:matches[^1].Index+matches[^1].Length;
        EnchantRequire(string.IsNullOrWhiteSpace(text[end..]),"malformed card string list");
        return matches.Select(x=>x.Groups[1].Value.Trim()).ToArray();
    }
    private static bool EnchantHash(string value)=>value is {Length:64} && value.All(Uri.IsHexDigit);
    private static void EnchantRequire(bool condition,string reason)
    {if(!condition)throw new InvalidDataException("Equipment enchant PVF: "+reason);}
}
