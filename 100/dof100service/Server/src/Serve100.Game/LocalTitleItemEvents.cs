using System.Text.Json;

namespace Serve100.Game;

// 只在对应动作通过业务校验后调用。进度随角色和道具同笔提交，丢弃、出售和仓库转移不触发。
public static class LocalTitleItemEvents
{
    public static LocalCharacter Used(LocalCharacter character,uint template,uint count=1)
    {
        // 6532 只认技能扣晶。2600655 既是指定秘药也是炼金制品，两项都应推进。
        foreach(var rule in LocalTitleQuestRules.Catalog)
        {
            if(rule.Type!="use item"||rule.Quest==6532)continue;
            var data=rule.Data;
            for(int i=1;i<data.Length;i+=2)
                if(data[i]==template)
                {
                    character=LocalTitleQuestRules.Credit(character,rule,checked((int)count));
                    break;
                }
        }
        return character;
    }

    public static LocalCharacter SkillReset(LocalCharacter character)
    {
        foreach(var rule in LocalTitleQuestRules.Catalog)
            if(rule is {Quest:6577,Type:"ui click",Data:[1]})return LocalTitleQuestRules.Credit(character,rule);
        return character;
    }

    public static LocalCharacter AvatarDisassembled(LocalCharacter character)
    {
        foreach(var rule in LocalTitleQuestRules.Catalog)
            if(rule is {Quest:6584,Type:"disjoint item",SubType:0})return LocalTitleQuestRules.Credit(character,rule);
        return character;
    }

    public static LocalCharacter Disassembled(LocalCharacter character,LocalAssetsSnapshot before,LocalEquipmentDisassemblyPlan plan)
        =>LocalPetArtifactTrade.Remove(Disassembled(character,before,plan.Assets),plan.Artifacts);

    internal static LocalCharacter Disassembled(LocalCharacter character,LocalAssetsSnapshot before,LocalAssetsSnapshot after)
    {
        // 一批只计一次。同色小晶块本次新增量达到门槛才算，不合并不同颜色或已有库存。
        static long Count(LocalAssetsSnapshot assets,int id)=>assets.Items.Where(row=>row.Template.TemplateId==id).Sum(row=>(long)row.Count);
        foreach(var rule in LocalTitleQuestRules.Catalog)
            if(rule is {Quest:6537,Type:"disjoint item",SubType:1})
                for(int i=1;i+1<rule.Data.Length;i+=2)
                    if(Count(after,rule.Data[i])-Count(before,rule.Data[i])>=rule.Data[i+1])
                        return LocalTitleQuestRules.Credit(character,rule);
        return character;
    }

    // 复用本次打造收据。继承、改造和直升券虽能改等级，但不属于强化或增幅尝试。
    public static LocalCharacter Crafted(LocalCharacter character,LocalAssetsSnapshot before,LocalAssetsSnapshot next,
        ILocalEquipmentCraftCatalog catalog)
    {
        if(LocalTitleQuestRules.Catalog.IsDefaultOrEmpty||!next.Receipts.TryGetValue(LocalEquipmentCraftRules.Key(before),out var receipt))
            return character;
        var input=JsonSerializer.Deserialize<LocalEquipmentCraftInput>(receipt.Input)!;
        if(input.Command.Method is not (LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify))return character;
        var result=JsonSerializer.Deserialize<LocalEquipmentCraftResult>(receipt.Result)!;
        if(result.Consumable is not (null or LocalEquipmentTicketKind.PortableReinforce or LocalEquipmentTicketKind.PortableAmplify))
            return character;
        int rarity=catalog.FindEquipment(input.Command.TemplateId)!.Rarity;
        foreach(var rule in LocalTitleQuestRules.Catalog)
        {
            if(rule is not {Type:"amplify item",Data:[var level,var quality,-1]})continue;
            if(quality==2&&rarity is not (2 or 3 or 4 or 6 or 7))continue;
            if(rule.SubType==0&&result.Succeeded&&result.NewLevel>result.PreviousLevel&&result.NewLevel>=level
                ||rule.SubType==3&&input.Command.Method==LocalEquipmentCraftMethod.Reinforce&&result.ResultCode==3)
                character=LocalTitleQuestRules.Credit(character,rule);
        }
        return character;
    }
}
