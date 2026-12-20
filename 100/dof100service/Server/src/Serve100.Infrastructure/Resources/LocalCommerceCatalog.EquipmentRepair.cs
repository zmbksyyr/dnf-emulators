using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    private readonly HashSet<uint> _repairNpcs=[];
    private readonly Dictionary<uint,LocalEquipmentRepairDefinition> _repairItems=[];
    private bool _repairRatePrepared;
    private float? _repairRate;
    private bool _craftedRepairPrepared,_craftedRepair;
    public void RequireRepair(LocalCharacter character,uint sourceContext)
    {
        Ready();
        // ItemShop clears the coupon/repair-item inventory source to -1.
        // Neither a positive inventory slot nor a truncated NPC ID authorizes it.
        if(sourceContext!=ushort.MaxValue)throw new InvalidDataException("Repair-item sources are unsupported");
        if(_townScenes is not null && _repairNpcs.Any(placed=>_townScenes.HasNpc(character,placed)
            && _merchantNpcs.Contains(placed) && _visibility!.Allows(character,placed)))return;
        throw new InvalidDataException("Default repair has no visible admitted merchant in the current area/story phase");
    }
    public LocalEquipmentRepairDefinition? FindRepair(uint template)
    {
        Ready();
        if(_repairItems.TryGetValue(template,out var repair))return repair;
        return !_preheatedItems.Contains(template)&&_resources.TryResolve("equipment",template)!=null?LateItem(template)?.Repair:null;
    }
    private LocalEquipmentRepairDefinition? ParseEquipmentRepair(uint id,string path,string text)
    {
        try
        {
            var fields=new GiftResourceScript(text).Fields;
            string Unique(string name)
            {
                var found=fields.Where(field=>field.Name==name).ToArray();
                return found.Length==1?found[0].Value.Trim():"";
            }
            string priceText=Unique("repair price"),gradeText=Unique("grade"),durabilityText=Unique("durability");
            if(!int.TryParse(priceText,NumberStyles.None,CultureInfo.InvariantCulture,out int price)
                || !int.TryParse(gradeText,NumberStyles.None,CultureInfo.InvariantCulture,out int grade)
                || !ushort.TryParse(durabilityText,NumberStyles.None,CultureInfo.InvariantCulture,out ushort durability))return null;
            if(!_repairRatePrepared)
            {
                var rates=new GiftResourceScript(_resources.Text("equipment/pricetable.tbl")).Fields.Where(field=>field.Name=="repair cost").ToArray();
                if(rates.Length==1 && float.TryParse(rates[0].Value.Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out float parsed))_repairRate=parsed;
                _repairRatePrepared=true;
            }
            if(_repairRate is not {} rate)return null;
            if(!_craftedRepairPrepared)
            {
                bool UnitRates(string path)
                {
                    string? script=_resources.OptionalText(path);if(script is null)return false;
                    string field=CommerceResourceTexts.Block(script,"repair cost rate by upgrade level");
                    var values=field.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
                    return values.Length==108 && values.All(value=>float.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out float number)&&number==1f);
                }
                _craftedRepair=UnitRates("etc/upgrade.etc")&&UnitRates("etc/amplifyupgrade.etc");_craftedRepairPrepared=true;
            }
            var definition=new LocalEquipmentRepairDefinition(id,_resources.Hash(path),grade,price,durability,rate){SupportsCrafted=_craftedRepair};
            _=LocalEquipmentRepairRules.Cost(definition,0);
            return definition;
        }
        catch(InvalidDataException){return null;}
        catch(OverflowException){return null;}
    }
}
