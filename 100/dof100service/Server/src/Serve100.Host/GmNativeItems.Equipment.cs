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
    {
        if(GmNativeCatalog.Get("equipment-options") is not {ValueKind:JsonValueKind.Array} catalog)
            throw new InvalidDataException("尚未加载本版装备词条目录。");
        return catalog.EnumerateArray().ToDictionary(row=>Number(row,"itemId",1));
    }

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
        foreach(var row in ReadEquipment(s))
        {
            if(!catalog.TryGetValue(row.ItemId,out var template))continue;
            // Clone the static rules. No field describing the character or current
            // selection may be taken from the template example.
            var item=JsonObject.Create(template)!;
            item["list"]=row.List;
            item["slot"]=row.Slot;
            item["locationLabel"]=(row.List==3?"穿戴":"背包")+$"·第 {row.Slot} 格";
            item["upgrade"]=row.Upgrade;
            item["amplifyType"]=row.Amplify;
            var choice=item["changeAbility"]!;
            choice["rawChangeAbility"]=row.Option;
            choice["pendingChangeAbility"]=row.Pending;
            choice["slots"]![0]!["currentOption"]=row.Option;
            int group=MaterialGroup(template.GetProperty("residualScent"),row.Material);
            item["locked"]=row.Locked||group is not (0 or 1 or 3)||row.Grades>65535||row.Pending!=0;
            var scent=item["residualScent"]!;
            scent["currentGroup"]=group;
            scent["currentMaterial"]=row.Material;
            foreach(var (key,kind) in new[]{("normalSlots",1),("synergySlots",3)})
                for(int i=0;i<2;i++)
                    scent[key]![i]!["currentIndex"]=kind==group?(row.Grades>>(8*i))&255:0;
            items.Add(item);
        }
        return new {s.AccountId,s.CharacterId,s.Revision,items,editable=true,online=false};
    }

    private static int Option(JsonElement input,JsonElement slot,bool allowZero)
    {
        if(input.ValueKind==JsonValueKind.Number&&input.TryGetInt32(out int option)&&option is >=0 and <=255
            &&((allowZero&&option==0)||slot.GetProperty("choices").EnumerateArray().Any(c=>Number(c,"id")==option)))
            return option;
        throw new InvalidDataException("所选词条不属于本版该装备的可选范围。");
    }

    private static string SetEquipmentOptions(Store s,JsonElement data)
    {
        long list=Number(data,"list",0,255),slot=Number(data,"slot",0,32767),item=Number(data,"itemId",1);
        if(!EquipmentCatalog().TryGetValue(item,out var template))
            throw new InvalidDataException("该装备没有经过核对的词条目录。");
        var row=ReadEquipment(s).SingleOrDefault(i=>i.List==list&&i.Slot==slot&&i.ItemId==item)
            ??throw new InvalidDataException("装备已变化，请刷新后重试。");
        if(row.Locked||row.Pending!=0||row.Grades>65535)
            throw new InvalidDataException("装备已锁定、有待确认的遴选，或现有属性无法无损修改。");
        foreach(string field in new[]{"remodelStage","mythologyGrades","ozmaGrades"})
            if(data.TryGetProperty(field,out var other)&&other.ValueKind!=JsonValueKind.Null)
                throw new InvalidDataException("该装备只支持圣者遴选和残香词条。");
        var rules=template.GetProperty("changeAbility").GetProperty("slots");
        if(rules.GetArrayLength()!=1||!data.TryGetProperty("changeAbilityOptions",out var chosen)
            ||chosen.ValueKind!=JsonValueKind.Array||chosen.GetArrayLength()!=1)
            throw new InvalidDataException("请为该装备选择一个圣者遴选词条。");
        int option=Option(chosen[0],rules[0],allowZero:true);
        var scent=template.GetProperty("residualScent");
        long material=Number(data,"residualMaterial");
        int group=MaterialGroup(scent,material);
        if(group is not (0 or 1 or 3)||MaterialGroup(scent,row.Material) is not (0 or 1 or 3))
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
        if(s.Execute("""
            INSERT INTO native_item_growth(character_id,list,slot,template,upgrade,amplify_type,amplify_value,
                enchant,enchant_level,change_ability,amalgamation,custom_ability_grades)
            VALUES($c,$p0,$p1,$p2,0,0,0,0,0,$p3,$p4,$p5)
            ON CONFLICT(character_id,list,slot) DO UPDATE SET
                change_ability=excluded.change_ability,amalgamation=excluded.amalgamation,
                custom_ability_grades=excluded.custom_ability_grades
            WHERE template=excluded.template AND cargo_locked=0 AND pending_change_ability=0
            """,list,slot,item,option,material,grades)!=1)throw new InvalidDataException("装备已变化，请刷新后重试。");
        RecordCollection(s);
        return "装备遴选和残香词条已保存。";
    }
}
