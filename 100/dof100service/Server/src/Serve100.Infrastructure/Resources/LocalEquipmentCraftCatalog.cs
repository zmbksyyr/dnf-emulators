using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Startup and pre-plan preparation read PVF. Quotes and transaction revalidation use frozen definitions.</summary>
public sealed partial class LocalEquipmentCraftCatalog : ILocalEquipmentCraftCatalog,ILocalGuildCompoundCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly LocalCommerceCatalog? _commerce;
    private ImmutableDictionary<uint,LocalEquipmentCraftEquipmentDefinition> _equipment=ImmutableDictionary<uint,LocalEquipmentCraftEquipmentDefinition>.Empty;
    private readonly object _preparationGate=new();
    private ImmutableDictionary<uint,LocalEquipmentTicketDefinition?> _tickets=ImmutableDictionary<uint,LocalEquipmentTicketDefinition?>.Empty;
    // Event-only tickets are not part of ordinary acquisition catalogs. Preparse
    // their resource effects so a granted instance can always be used.
    public static readonly ImmutableArray<uint> TicketTemplateIds=
    [
        // Fixed event tickets (+3/+5/+7/+10/+12).
        8233,8234,8235,8236,8237,8324,
        // Probability event tickets (1/5/10/30/50/90%) and their 30-day forms.
        8308,8309,8310,8311,8312,8313,8314,8315,8316,8317,8318,8319,8320,8321,8322,8323,
        8440,8441,8442,8443,8444,8445,8446,8447,8448,8449,8450,8451,8452,8453,8454,8455,
        // 30-day named tickets: +7/+10/+11/+12 at 30/50/70/90%.
        10008086,10008087,10008088,10008089,10008090,10008091,10008092,10008093,10008094,
        10008095,10008096,10008097,10008098,10008099,10008100,10008101,10008102,10008103,
        10008104,10008105,10008106,10008107,
        // Amplification books and the existing event-only entries.
        8238,490017081,490017082,490017083
    ];
    public LocalEquipmentCraftCatalog(PvfResourceProvider resources,LocalCommerceCatalog? commerce=null,
        LocalPvfItemTemplates? items=null,LocalOculusBossEquipmentCatalog? mythology=null)
    {_resources=new(resources);_commerce=commerce;_textureItems=items??new(resources);_textureMythology=mythology;}
    private LocalEquipmentCraftCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public static LocalEquipmentCraftCatalog Parse(IReadOnlyDictionary<string,string> texts,IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>> indices)
        =>new(new CommerceResourceTexts(texts,indices));
    public IEnumerable<uint> TemplateIds=>UpgradeResourceItems.Concat(DestructionTemplateIds).Concat(_enchants.Keys).Distinct();
    public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint id)=>_equipment.GetValueOrDefault(id);
    public LocalEquipmentTicketDefinition? FindEquipmentTicket(uint id)=>_tickets.GetValueOrDefault(id);

    private sealed record EquipmentPreparation(LocalEquipmentCraftEquipmentDefinition? Definition);

    public int Prepare(IEnumerable<uint> ids)
    {
        lock(_preparationGate)return PrepareCore(ids);
    }
    public void PrepareUse(uint target,uint material)
    {
        lock(_preparationGate)
        {
            if(!_equipment.ContainsKey(target))PrepareCore([target]);
            if(material!=0 && !_tickets.ContainsKey(material))PrepareTickets([material]);
        }
    }

    private int PrepareCore(IEnumerable<uint> ids)
    {
        PrepareUpgradeRules();var all=ids.Distinct().ToArray();var next=_equipment.ToBuilder();
        foreach(uint id in all)
        {
            if(next.ContainsKey(id) || _resources.TryResolve("equipment",id) is not {} path)continue;
            var prepared=_resources.Cached("craft-equipment-v2",id.ToString(CultureInfo.InvariantCulture)+"|"+path,
                ()=>new EquipmentPreparation(ReadEquipment(id,path)));
            if(prepared.Definition is {} equipment)next.Add(id,equipment);
        }
        _equipment=next.ToImmutable();PrepareTickets(all);PrepareEnchant(all);PrepareDestruction(all);return _equipment.Count;
    }

    private LocalEquipmentCraftEquipmentDefinition? ReadEquipment(uint id,string path)
    {
        try
        {
            string text=ResolveImport(_resources.Text(path),path);var match=Regex.Match(CommerceResourceTexts.Section(text,"equipment type").Trim(),@"^`(\[[^\]]+\])`(?:\s+\d+)?$");
            if(!match.Success)return null;
            string type=match.Groups[1].Value.ToLowerInvariant();
            short slot=type switch {"[weapon]"=>12,"[title name]"=>13,"[coat]"=>14,"[shoulder]"=>15,"[pants]"=>16,
                "[shoes]"=>17,"[waist]"=>18,"[amulet]"=>19,"[wrist]"=>20,"[ring]"=>21,"[support]"=>22,"[magic stone]"=>23,"[earring]"=>25,_=>-1};
            if(slot<0)return null;
            int Integer(string tag,int min,int max)
            {
                if(!int.TryParse(CommerceResourceTexts.Section(text,tag).Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int value)
                    || value<min || value>max)throw new InvalidDataException("Craft equipment metadata is missing or invalid: "+tag);return value;
            }
            // Explicit PVF opt-outs cannot be lost during conversion to the ordinary template.
            if(Regex.IsMatch(text,@"(?im)^\[(?:upgrade impossible|cannot upgrade|no upgrade|separate upgrade impossible)\]"))return null;
            string[] impossible=Regex.Matches(CommerceResourceTexts.Block(text,"impossible contents"),@"`([^`]+)`")
                .Select(m=>m.Groups[1].Value.ToLowerInvariant()).ToArray();
            int remodelGroup=0;string remodel=CommerceResourceTexts.Section(text,"remodel group").Trim();
            if(remodel.Length!=0 && (!int.TryParse(remodel,NumberStyles.None,CultureInfo.InvariantCulture,out remodelGroup)
                || remodelGroup is <1 or >255))
                throw new InvalidDataException("Craft equipment remodel group is invalid");
            bool canRemodel=remodelGroup>0 && !impossible.Contains("remodel");
            // A remodel group makes the item a wisdom product: native quotes accept
            // exactly one of the ordinary upgrade methods or remodeling, never both.
            bool remodelOnly=remodelGroup>0;
            // [trade] is the non-tradable EQU form. Wisdom products and sealable
            // legendary/epic items cannot receive inherited upgrades.
            string attach=CommerceResourceTexts.Section(text,"attach type").Trim();
            string? weaponFamily=null;
            if(type=="[weapon]")
            {
                // Subtype numbers repeat across jobs. The family folder joins
                // each weapon to the correct job and subtype in the EQU index.
                string normalized=path.Replace('\\','/').ToLowerInvariant();
                int last=normalized.LastIndexOf('/');
                if(last>0 && normalized.Contains("/weapon/",StringComparison.Ordinal))
                    weaponFamily=normalized[..last];
            }
            return new(id,_resources.Hash(path),type,slot,Integer("minimum level",1,100),Integer("grade",0,255),Integer("rarity",0,7))
            {CanReinforce=!remodelOnly && !impossible.Contains("upgrade"),
                CanAmplify=!remodelOnly && !impossible.Contains("amplify upgrade"),
                CanForge=!remodelOnly && !impossible.Contains("separate upgrade"),CanRemodel=canRemodel,
                CanEnchant=!remodelOnly && !impossible.Contains("enchant") && !impossible.Contains("enchant upgrade"),
                InheritanceRestricted=remodelOnly || impossible.Contains("inherit"),
                Tradable=attach is not ("" or "`[trade]`" or "`[account]`"),WeaponFamily=weaponFamily,
                RemodelGroup=canRemodel?remodelGroup:0};
        }
        catch(InvalidDataException){return null;} // Unsupported metadata does not authorize crafting.
    }

    // 限时复制品只写 [import script]；装备类型/等级/品级/稀有度/交易类型从被引用 EQU 继承。
    private string ResolveImport(string text,string path)
    {
        for(int depth=0;depth<4;depth++)
        {
            var child=new GiftResourceScript(text);
            var import=Regex.Match(child.Last("import script"),@"`(?:[^`]*/)?([0-9]+)\.equ`",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
            if(child.Fields.Any(f=>f.Name=="equipment type")||!import.Success
                ||!uint.TryParse(import.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint parentId)
                ||_resources.TryResolve("equipment",parentId) is not string indexed||indexed.Equals(path,StringComparison.OrdinalIgnoreCase))break;
            string source=_resources.Text(indexed).Replace("\r","");
            var inherited=new GiftResourceScript(source).Fields.Where(f=>f.Name switch
            {
                "equipment type" or "minimum level" or "grade" or "rarity" or "durability" or "usable job" or "/usable job"
                    or "import script" or "attach type" or "remodel group" =>
                    f.Name=="import script"||!child.Fields.Any(c=>c.Name==f.Name.TrimStart('/')),
                _=>false
            });
            text+="\n"+string.Join("\n",inherited.Select(f=>source[f.Start..f.End]));
            path=indexed;
        }
        return text;
    }

    public void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command)
    {
        if(command.Method is LocalEquipmentCraftMethod.Enchant or LocalEquipmentCraftMethod.Ticket)return;
        // C80 无指定 NPC 时，普通强化与增幅仍按城镇、装备、材料和金币逐项结算。
        if(command.Npc==-1 && command.Method is LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify)return;
        (_commerce??throw new InvalidDataException("Craft merchant scenes are unavailable")).RequireCraft(character,command.Method,command.Npc);
    }
}
