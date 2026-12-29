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

    public static LocalEquipmentEnchantDefinition ParseEnchant(uint id,string bead,string beadHash,string card,string cardHash,bool creature=false)
    {
        EnchantRequire(id is >0 and <=int.MaxValue && EnchantHash(beadHash) && EnchantHash(cardHash),"resource identity");
        EnchantRequire(CommerceResourceTexts.Section(bead,"stackable type").Trim()=="`[enchant waste]` 0","bead family");
        // 默认放行。拍卖起拍价、角标、使用地点等说明字段不影响附魔，不得因为“没见过”就拒绝。
        // 只有会改变附魔结果、而服务端执行不了的内容才拦。
        EnchantRequire(CommerceResourceTexts.Section(bead,"usable job").Trim() is "" or "`[all]`","bead use qualification");
        foreach(Match field in Regex.Matches(bead,@"(?m)^\[([^\]\r\n]+)\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
            EnchantRequire(field.Groups[1].Value.ToLowerInvariant() is not ("action type" or "variable need material"),"bead action has no server owner");
        var (minimumLevel,maximumLevel)=(EnchantNumbers(bead,"minimum level"),EnchantNumbers(bead,"maximum level"));
        var itemLevels=EnchantNumbers(bead,"check usable itemlevel");
        var materials=EnchantNumbers(bead,"need material");
        EnchantRequire(minimumLevel.Length<=1&&maximumLevel.Length<=1&&itemLevels.Length is 0 or 2&&materials.Length%2==0,"bead level or material grammar");
        var cost=ImmutableDictionary.CreateBuilder<uint,uint>();
        for(int i=0;i<materials.Length;i+=2)
        {
            EnchantRequire(materials[i]!=0&&materials[i]<=int.MaxValue&&materials[i+1]!=0&&!cost.ContainsKey(materials[i]),"bead material cost");
            cost.Add(materials[i],materials[i+1]);
        }
        uint cardId=EnchantCardIdentity(bead);
        EnchantRequire(CommerceResourceTexts.Section(card,"stackable type").Trim()=="`[material expert job]` 1","card family");
        string[] strings=EnchantStrings(CommerceResourceTexts.Section(card,"string data"));
        EnchantRequire(strings.Length>=2 && strings[0].Length>0,"card equipment types absent");
        string[] types=strings.Skip(1).Select(x=>x.ToLowerInvariant()).Distinct().ToArray();
        string[] supported=["[weapon]","[title name]","[coat]","[shoulder]","[pants]","[waist]","[shoes]",
            "[amulet]","[wrist]","[ring]","[support]","[magic stone]","[earring]"];
        // 同一张卡片可以同时支持宠物等其他部位，保留装备部位即可；只有宠物专用卡没有可附魔的装备。
        types=types.Where(x=>creature?x=="[creature]":supported.Contains(x,StringComparer.OrdinalIgnoreCase)).ToArray();
        EnchantRequire(types.Length!=0,"card equipment types unsupported");
        var targets=EnchantItemIds(bead,"target item id");
        if(creature&&EnchantItemIds(card,"target item id") is {Length:>0} pets)
        {
            targets=targets.IsEmpty?pets:targets.Intersect(pets).ToImmutableArray();
            EnchantRequire(!targets.IsEmpty,"bead and card target different pets");
        }
        return new(id,cardId,EnchantLevels(card),types.ToImmutableArray(),
            targets,EnchantItemIds(bead,"bead limited usable item"),beadHash,cardHash)
        {
            MinimumLevel=minimumLevel.Length==0?1:(int)Math.Min(minimumLevel[0],int.MaxValue),
            MaximumLevel=maximumLevel.Length==0?int.MaxValue:(int)Math.Min(maximumLevel[0],int.MaxValue),
            MinimumItemLevel=itemLevels.Length==0?0:(int)Math.Min(itemLevels[0],int.MaxValue),
            MaximumItemLevel=itemLevels.Length==0?int.MaxValue:(int)Math.Min(itemLevels[1],int.MaxValue),
            Materials=cost.ToImmutable()
        };
    }

    internal static uint EnchantCardIdentity(string bead)
    {
        string explicitId=CommerceResourceTexts.Section(bead,"monster card id").Trim();
        string fallbackId=CommerceResourceTexts.Section(bead,"enchant index").Trim();
        // A vector or two competing sources must not be turned into a random/first-card bead.
        EnchantRequire(explicitId.Length==0 || fallbackId.Length==0,"ambiguous bead card identity");
        string source=explicitId.Length>0?explicitId:fallbackId;
        EnchantRequire(uint.TryParse(source,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)
            && id is >0 and <=int.MaxValue,"single bead card identity absent");return id;
    }
    private static uint[] EnchantNumbers(string text,string tag)
        =>CommerceResourceTexts.Section(text,tag).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(x=>
        {
            EnchantRequire(uint.TryParse(x,NumberStyles.None,CultureInfo.InvariantCulture,out uint value),"invalid bead number: "+tag);return value;
        }).ToArray();
    private static ImmutableArray<uint> EnchantItemIds(string text,string tag)
    {
        string section=CommerceResourceTexts.Section(text,tag);
        if(string.IsNullOrWhiteSpace(section))return [];
        var ids=section.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(x=>
        {
            EnchantRequire(uint.TryParse(x,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)
                && id is >0 and <=int.MaxValue,"invalid bead target identity");return id;
        }).Distinct().ToImmutableArray();
        return ids;
    }
    internal static ImmutableArray<byte> EnchantLevels(string card)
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
