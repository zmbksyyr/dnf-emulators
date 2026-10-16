using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Only startup preparation reads PVF. Quotes and transaction revalidation use frozen definitions.</summary>
public sealed partial class LocalEquipmentCraftCatalog : ILocalEquipmentCraftCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly LocalCommerceCatalog? _commerce;
    private ImmutableDictionary<uint,LocalEquipmentCraftEquipmentDefinition> _equipment=ImmutableDictionary<uint,LocalEquipmentCraftEquipmentDefinition>.Empty;
    public LocalEquipmentCraftCatalog(PvfResourceProvider resources,LocalCommerceCatalog? commerce=null)
    {_resources=new(resources);_commerce=commerce;}
    private LocalEquipmentCraftCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public static LocalEquipmentCraftCatalog Parse(IReadOnlyDictionary<string,string> texts,IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>> indices)
        =>new(new CommerceResourceTexts(texts,indices));
    public IEnumerable<uint> TemplateIds=>UpgradeResourceItems.Concat(DestructionTemplateIds).Concat(_enchants.Keys).Distinct();
    public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint id)=>_equipment.GetValueOrDefault(id);
    public int Prepare(IEnumerable<uint> ids)
    {
        PrepareUpgradeRules();var all=ids.Distinct().ToArray();var next=_equipment.ToBuilder();
        foreach(uint id in all)
        {
            if(next.ContainsKey(id) || _resources.TryResolve("equipment",id) is not {} path)continue;
            try
            {
                string text=_resources.Text(path);var match=Regex.Match(CommerceResourceTexts.Section(text,"equipment type").Trim(),@"^`(\[[^\]]+\])`(?:\s+\d+)?$");
                if(!match.Success)continue;string type=match.Groups[1].Value.ToLowerInvariant();
                short slot=type switch {"[weapon]"=>12,"[title name]"=>13,"[coat]"=>14,"[shoulder]"=>15,"[pants]"=>16,
                    "[shoes]"=>17,"[waist]"=>18,"[amulet]"=>19,"[wrist]"=>20,"[ring]"=>21,"[support]"=>22,"[magic stone]"=>23,"[earring]"=>25,_=>-1};
                if(slot<0)continue;
                int Integer(string tag,int min,int max)
                {
                    if(!int.TryParse(CommerceResourceTexts.Section(text,tag).Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int value)
                        || value<min || value>max)throw new InvalidDataException("Craft equipment metadata is missing or invalid: "+tag);return value;
                }
                // Explicit PVF opt-outs cannot be lost during conversion to the ordinary template.
                if(Regex.IsMatch(text,@"(?im)^\[(?:upgrade impossible|cannot upgrade|no upgrade|separate upgrade impossible)\]"))continue;
                string[] impossible=Regex.Matches(CommerceResourceTexts.Block(text,"impossible contents"),@"`([^`]+)`")
                    .Select(m=>m.Groups[1].Value.ToLowerInvariant()).ToArray();
                next.Add(id,new(id,_resources.Hash(path),type,slot,Integer("minimum level",1,100),Integer("grade",0,255),Integer("rarity",0,7))
                {CanReinforce=!impossible.Contains("upgrade"),CanAmplify=!impossible.Contains("amplify upgrade"),CanForge=!impossible.Contains("separate upgrade")});
            }
            catch(InvalidDataException){/* Unsupported item metadata does not authorize crafting. */}
        }
        _equipment=next.ToImmutable();PrepareEnchant(all);PrepareDestruction(_equipment.Keys);return _equipment.Count;
    }
    public void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command)
    {
        if(command.Method==LocalEquipmentCraftMethod.Enchant)return;
        (_commerce??throw new InvalidDataException("Craft merchant scenes are unavailable")).RequireCraft(character,command.Method,command.Npc);
    }
}
