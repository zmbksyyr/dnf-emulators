using System.Collections.Immutable;

namespace Serve100.Game;

public interface ILocalBladeEquipmentCatalog
{
    LocalItemTemplate BladeEquipment(uint id);
}

public static class LocalBladeEquipment
{
    public const uint Badge=490022512;
    // 本版 equipment.lst 中与 2021 活动的八档 Gear 表交集，共 1006 件 [活动] 装备。
    // 连号段只压缩表里的实际成员。普通史诗也出现在高阶预览中，不能据预览把它们当活动装备分解。
    internal static readonly (uint First,uint Last)[] Ranges=[
        (400060193,400060200),(400060241,400060384),(400110188,400110195),(400110236,400110379),
        (400160187,400160194),(400160227,400160338),(400210188,400210195),(400210228,400210339),
        (400260194,400260201),(400260242,400260385),(400300510,400300573),(400310504,400310567),
        (400320505,400320512),(400320570,400320625),(400340594,400340617),(400340626,400340640),
        (400350514,400350537),(400350546,400350560),(400390376,400390399),(401010100,401010107),
        (401010110,401010117)
    ];
    public static bool Contains(uint id)
    {
        if(id<Ranges[0].First||id>Ranges[^1].Last)return false;
        foreach(var (first,last) in Ranges)if(id>=first&&id<=last)return true;
        return false;
    }

    // 与 2021 的试炼结算一致，特殊怪必掉，普通怪单次 12%。复用局种子避免重放重抽。
    public static LocalDungeonDropReward? Roll(ImmutableArray<uint> pool,LocalDungeonMonster monster,
        ILocalBladeEquipmentCatalog catalog,Random rng)
    {
        if(pool.IsDefaultOrEmpty||monster.Dummy||monster.AiScriptIndex!=null)return null;
        if(monster.Type<2&&!LocalBladeFestivalRules.Named(monster.Code)&&rng.Next(100)>=12)return null;
        var id=pool[rng.Next(pool.Length)];
        var gear=catalog.BladeEquipment(id);
        if(gear.TemplateId!=id||!Contains(id)||gear.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment))
            throw new InvalidDataException("Blade stage has an invalid equipment template");
        return new(0,gear,(uint)rng.Next(1,999999999),gear.MaximumDurability);
    }
}
