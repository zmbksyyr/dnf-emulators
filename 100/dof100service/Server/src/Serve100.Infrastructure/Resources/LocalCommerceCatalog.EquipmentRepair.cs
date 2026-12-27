using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    private readonly HashSet<uint> _repairNpcs=[];
    private readonly Dictionary<uint,LocalEquipmentRepairDefinition> _repairItems=[];
    // Late GM/mail sources are checked during planning. Both entries (including
    // unsupported definitions) stay resident for the writer's second check.
    private readonly ResourceReadCache<uint,LocalItemTemplate?> _repairTools=new(2,2,1,static _=>1);
    private bool _repairRatePrepared;
    private float? _repairRate;
    private bool _craftedRepairPrepared,_craftedRepair;
    public void RequireRepair(LocalCharacter character,uint sourceContext)
    {
        Ready();
        // ItemShop clears the coupon/repair-item inventory source to -1.
        // Neither a positive inventory slot nor a truncated NPC ID authorizes it.
        if(sourceContext!=ushort.MaxValue)throw new InvalidDataException("NPC repair requires the default item source");
        // 普通金币修理没有商店身份，单价只取装备表。只核对本区有绑定商店的 NPC；
        // 不套用买卖的剧情可见性，否则切斯特净化之圣杯等动态商店开得了却修不了。
        if(_townScenes is not null && _repairNpcs.Any(placed=>_townScenes.HasNpc(character,placed)))return;
        throw new InvalidDataException("Default repair has no shop placement in the current area");
    }
    public LocalEquipmentRepairDefinition? FindRepair(uint template)
    {
        Ready();
        if(_repairItems.TryGetValue(template,out var repair))return repair;
        return !_preheatedItems.Contains(template)&&_resources.TryResolve("equipment",template)!=null?LateItem(template)?.Repair:null;
    }
    public int QuickRepairPercent {get;private set;}
    private void PrepareQuickRepair()
    {
        if(_resources.OptionalText("equipment/pricetable.tbl") is {} text
            &&CommerceResourceTexts.Numbers(CommerceResourceTexts.Block(text,"quick repair cost rate")) is [var rate]
            &&rate is >0 and <=10000&&rate==(int)rate)QuickRepairPercent=(int)rate;
    }
    public bool IsRepairTool(LocalItemTemplate template)
    {
        Ready();
        uint id=template.TemplateId;
        if(id is not (LocalEquipmentRepairRules.RepairTool or LocalEquipmentRepairRules.LostLandTool)
            || template.Kind!=LocalItemKind.Stackable)return false;
        try
        {
            var source=_repairTools.Get(id,()=>ReadRepairTool(id));
            // PvfGiftItem identifies the acquisition path, not a use permission.
            return source is not null && template==(source with {PvfGiftItem=template.PvfGiftItem});
        }
        catch(IOException ex){throw new InvalidDataException("Repair tool resource is unavailable",ex);}
    }
    private LocalItemTemplate? ReadRepairTool(uint id)
    {
        try
        {
            if(_resources.TryResolve("stackable",id) is not {} path)return null;
            string text=_resources.Text(path);
            var script=new GiftResourceScript(text);
            bool restricted=id==LocalEquipmentRepairRules.LostLandTool;
            if(script.Section("stackable type")!="`[etc]` 1" || script.Section("action type")!="`[repair coupon]`"
                || script.Section("action usable dungeon")!=(restricted?LocalEquipmentRepairRules.LostLandDungeon.ToString(CultureInfo.InvariantCulture):"")
                || script.Section("action usable place")!=(restricted?"`[dungeon]`":""))return null;
            // Match the frozen instance created by native-save import and GM
            // grants. Its resource hash must belong to this catalog's PVF.
            return LocalPvfItemTemplates.ParseGm(id,false,text,_resources.Hash(path));
        }
        catch(InvalidDataException){return null;}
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
            LocalEquipmentRepairGrowth? growth=null;
            // 成长装备把修理价写成 [level linear ability] 里的“低 高”，段首两个数是等级区间。
            if(!int.TryParse(priceText,NumberStyles.None,CultureInfo.InvariantCulture,out _)
                && CommerceResourceTexts.Block(text,"level linear ability") is {Length:>0} linear)
            {
                int[] Pair(string value)
                {
                    var parts=value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
                    return parts.Length==2&&int.TryParse(parts[0],NumberStyles.None,CultureInfo.InvariantCulture,out int a)
                        &&int.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out int b)?[a,b]:[];
                }
                int[] Field(string name)=>Pair(System.Text.RegularExpressions.Regex.Match(linear,@"(?ms)^\["+name+@"\]([^\[]*)").Groups[1].Value);
                if(Pair(linear.Split('[')[0]) is [var low,var high]&&high>low&&Field("repair price") is [var cheap,var full]&&Field("grade") is [var first,var last])
                {
                    growth=new(low,high,first,cheap);
                    priceText=full.ToString(CultureInfo.InvariantCulture);gradeText=last.ToString(CultureInfo.InvariantCulture);
                }
            }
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
            var definition=new LocalEquipmentRepairDefinition(id,_resources.Hash(path),grade,price,durability,rate){SupportsCrafted=_craftedRepair,Growth=growth};
            _=LocalEquipmentRepairRules.Cost(definition,0);
            return definition;
        }
        catch(InvalidDataException){return null;}
        catch(OverflowException){return null;}
    }
}
