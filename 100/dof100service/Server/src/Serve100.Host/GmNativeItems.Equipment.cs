using Serve100.Game;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Serve100.Host;

internal static partial class GmNativeItems
{
    private sealed record Equipment(int List,int Slot,long ItemId,int Upgrade,int Amplify,bool Locked,
        long Option,long Pending,long Material,long Grades);

    private static Equipment[] ReadEquipment(Store s)=>s.Rows("""
        SELECT i.list,i.slot,i.template,coalesce(g.upgrade,0),coalesce(g.amplify_type,0),
               (coalesce(g.cargo_locked,0)<>0 OR coalesce(p.state,0)<>0 OR coalesce(g.template,i.template)<>i.template
                OR coalesce(p.template,i.template)<>i.template),
               coalesce(g.change_ability,0),coalesce(g.pending_change_ability,0),
               coalesce(g.amalgamation,0),coalesce(g.custom_ability_grades,0)
        FROM native_item i LEFT JOIN native_item_growth g USING(character_id,list,slot)
        LEFT JOIN native_item_protection p USING(character_id,list,slot)
        WHERE i.character_id=$c AND i.list IN (0,3) ORDER BY i.list,i.slot
        """,r=>new Equipment(r.GetInt32(0),r.GetInt32(1),r.GetInt64(2),r.GetInt32(3),r.GetInt32(4),
            r.GetBoolean(5),r.GetInt64(6),r.GetInt64(7),r.GetInt64(8),r.GetInt64(9)));

    private static Dictionary<long,JsonElement> EquipmentCatalog()
        =>GmNativeCatalog.Get("equipment-options") is {ValueKind:JsonValueKind.Array} catalog
            ?catalog.EnumerateArray().ToDictionary(row=>Number(row,"itemId",1)):[];

    private static JsonElement? Template(Dictionary<long,JsonElement> catalog,long id)
        =>catalog.TryGetValue(id,out var row)?row:GmPvfEquipmentOptions.Lookup(id);

    private static int MaterialGroup(JsonElement scent,long material)
    {
        if(material==0)return 0;
        foreach(var item in scent.GetProperty("availableMaterials").EnumerateArray())
            if(Number(item,"template")==material)return (int)Number(item,"group",1,3);
        return -1;
    }

    private static object EquipmentOptions(Store s)
    {
        var catalog=EquipmentCatalog();
        var items=new List<JsonObject>();
        var saved=new List<JsonObject>();
        foreach(var row in ReadEquipment(s))
        {
            string location=(row.List==3?"穿戴":"背包")+$" · 第 {row.Slot} 格";
            if(Template(catalog,row.ItemId) is not {} template)
            {
                saved.Add(new JsonObject {
                    ["list"]=row.List,["slot"]=row.Slot,["itemId"]=row.ItemId,["upgrade"]=row.Upgrade,
                    ["amplifyType"]=row.Amplify,["locked"]=row.Locked,["name"]=$"装备 #{row.ItemId}",
                    ["locationLabel"]=location,["refusal"]="本装备没有已核对的遴选或残香配置，仅显示已保存的属性。",
                    ["savedOptions"]=new JsonObject {["option"]=row.Option,["pending"]=row.Pending,
                        ["material"]=row.Material,["grades"]=row.Grades}
                });
                continue;
            }
            // Clone the static rules. No field describing the character or current
            // selection may be taken from the template example.
            var item=JsonObject.Create(template)!;
            item["list"]=row.List;
            item["slot"]=row.Slot;
            item["locationLabel"]=location;
            item["upgrade"]=row.Upgrade;
            item["amplifyType"]=row.Amplify;
            var choice=item["changeAbility"]!;
            choice["rawChangeAbility"]=row.Option;
            choice["pendingChangeAbility"]=row.Pending;
            choice["slots"]![0]!["currentOption"]=row.Option;
            var rule=template.GetProperty("changeAbility").GetProperty("slots")[0];
            bool valid=row.Option==0||HasChoice(rule,row.Option);
            if(item["residualScent"] is {} scent)
            {
                var table=template.GetProperty("residualScent");
                int group=MaterialGroup(table,row.Material);
                valid&=group is 0 or 1 or 3&&row.Grades is >=0 and <=65535&&(group!=0||row.Grades==0);
                scent["currentGroup"]=group;
                scent["currentMaterial"]=row.Material;
                foreach(var (key,kind) in new[]{("normalSlots",1),("synergySlots",3)})
                    for(int i=0;i<2;i++)
                    {
                        long index=kind==group?(row.Grades>>(8*i))&255:0;
                        if(kind==group&&!HasChoice(table.GetProperty(key)[i],index))valid=false;
                        scent[key]![i]!["currentIndex"]=index;
                    }
            }
            else valid&=row.Material==0&&row.Grades==0;
            item["locked"]=row.Locked||!valid||row.Pending!=0;
            if(!valid)item["refusal"]="现有词条不在本版可选范围内，为保留原值只允许查看。";
            items.Add(item);
        }
        bool missing=items.Count==0;
        items.AddRange(saved);
        return new {s.AccountId,s.CharacterId,s.Revision,items,editable=!missing,online=false,catalogMissing=missing,
            refusal=missing?"当前角色没有符合本版词条表的装备。强化、附魔等基础属性可到背包修改。":null};
    }

    private static bool HasChoice(JsonElement slot,long option)
        =>slot.GetProperty("choices").EnumerateArray().Any(c=>Number(c,"id")==option);

    private static int Option(JsonElement input,JsonElement slot,bool allowZero)
    {
        if(input.ValueKind==JsonValueKind.Number&&input.TryGetInt32(out int option)&&option is >=0 and <=255
            &&((allowZero&&option==0)||HasChoice(slot,option)))
            return option;
        throw new InvalidDataException("所选词条不属于本版该装备的可选范围。");
    }

    internal static LocalGmEquipmentOptions ParseOptions(JsonElement data)
    {
        if(Template(EquipmentCatalog(),Number(data,"itemId",1)) is not {} template)
            throw new InvalidDataException("该装备没有经过核对的词条目录。");
        foreach(string field in new[]{"remodelStage","mythologyGrades","ozmaGrades"})
            if(data.TryGetProperty(field,out var other)&&other.ValueKind!=JsonValueKind.Null)
                throw new InvalidDataException("该装备只支持圣者遴选和残香词条。");
        var rules=template.GetProperty("changeAbility").GetProperty("slots");
        if(rules.GetArrayLength()!=1||!data.TryGetProperty("changeAbilityOptions",out var chosen)
            ||chosen.ValueKind!=JsonValueKind.Array||chosen.GetArrayLength()!=1)
            throw new InvalidDataException("请为该装备选择一个圣者遴选词条。");
        int option=Option(chosen[0],rules[0],allowZero:true);
        if(!template.TryGetProperty("residualScent",out var scent)||scent.ValueKind==JsonValueKind.Null)
        {
            if(data.TryGetProperty("residualMaterial",out _)||data.TryGetProperty("residualOptions",out _))
                throw new InvalidDataException("此装备不支持残香。");
            return new((byte)option,0,0,[]);
        }
        long material=Number(data,"residualMaterial");
        int group=MaterialGroup(scent,material);
        if(group is not (0 or 1 or 3))
            throw new InvalidDataException("无法识别该装备的残香材料。");
        int grades=0;
        if(group!=0)
        {
            if(!data.TryGetProperty("residualOptions",out var options)||options.ValueKind!=JsonValueKind.Array
                ||options.GetArrayLength()!=2)throw new InvalidDataException("请完整选择两项残香词条。");
            var slots=scent.GetProperty(group==1?"normalSlots":"synergySlots");
            grades=Option(options[0],slots[0],false)|(Option(options[1],slots[1],false)<<8);
        }
        else if(data.TryGetProperty("residualOptions",out var extras)&&extras.ValueKind!=JsonValueKind.Null)
            throw new InvalidDataException("未选择残香材料时不能指定词条。");
        return new((byte)option,(uint)material,(ushort)grades,[..scent.GetProperty("availableMaterials").EnumerateArray()
            .Where(row=>Number(row,"group",1,3) is 1 or 3).Select(row=>(uint)Number(row,"template",1)).Order()]);
    }
}
