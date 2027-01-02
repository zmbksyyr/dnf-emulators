using System.Collections.Immutable;

namespace Serve100.Game;

// 工作台的伤害类型只影响上衣和下装。宝珠按本版物品表选，卡片与最高可用等级由 PVF 解析。
public sealed record LocalGraduationEnchant(LocalEquipmentCraftEquipmentDefinition Equipment,LocalEquipmentEnchantDefinition Bead)
{
    public static uint BeadFor(ushort slot,byte mode)=>slot switch
    {
        12=>490705764,13=>490709200,
        14 or 16=>mode switch {1=>10316084,2=>10316082,3=>10316070,4=>10316080,_=>0},
        15=>490709573,17=>490709571,18=>490709572,
        19 or 20 or 21=>10320041,22=>490021389,23=>490021750,25=>10317424,
        _=>0
    };

    public static ImmutableDictionary<uint,LocalGraduationEnchant> Prepare(ILocalEquipmentCraftCatalog catalog,
        ImmutableArray<LocalGmItemTarget> targets,byte mode)
    {
        var prepared=ImmutableDictionary.CreateBuilder<uint,LocalGraduationEnchant>();
        foreach(var target in targets)
        {
            uint id=BeadFor(target.Slot,mode);
            if(target.List!=3||id==0)throw new InvalidDataException("毕业附魔仅支持身上穿戴的普通装备。");
            catalog.PrepareUse(target.Template,0);
            if(catalog.FindEquipment(target.Template) is not {} gear||gear.TargetEquipmentSlot!=target.Slot
                ||catalog.FindEnchant(id) is not {CardTemplateId:>0,UpgradeLevels.Length:>0} bead)continue;
            // 这三颗防具宝珠的卡片禁用普通、高级、稀有、神器与勇者。称号卡禁用普通和高级。
            if(target.Slot is 15 or 17 or 18&&gear.Rarity is not (4 or 6 or 7)||target.Slot==13&&gear.Rarity<2)continue;
            prepared[target.Template]=new(gear,bead);
        }
        return prepared.ToImmutable();
    }
}
