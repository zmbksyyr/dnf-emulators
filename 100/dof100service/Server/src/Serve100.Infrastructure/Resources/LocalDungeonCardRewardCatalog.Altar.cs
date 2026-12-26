using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCardRewardCatalog
{
    // 祭坛每局只抽一次并随通关收据入账，不需要可重算的抽样；公式与普通免费翻牌相同，难度和评分加成为 1。
    internal uint AltarGold(byte level,uint weightedKills,Random random)
    {
        if(!Current.Levels.TryGetValue(level,out var row))throw new InvalidDataException("Altar level has no card gold row");
        ulong piece=(ulong)row.Amount*175/1000*weightedKills/2/2;
        return (uint)Math.Clamp(piece*(ulong)(100+random.Next(-row.Variance,row.Variance+1))/100,1UL,uint.MaxValue);
    }

    internal LocalAssetGrant? AltarItem(byte level,DateTimeOffset now,Random random)
    {
        var snapshot=Current;
        if(snapshot.Rarity.IsEmpty||!snapshot.Windows.TryGetValue(level,out var window))return null;
        int roll=random.Next(1_000_000),rarity=0;
        while(rarity<snapshot.Rarity.Length&&roll>=snapshot.Rarity[rarity])rarity++;
        long end=now.ToUnixTimeSeconds();
        var pool=snapshot.Equipment.Where(row=>row.Rarity==rarity&&row.Template is {} item&&!(item.ResourceExpiration<=end)
            &&row.Grade>=Math.Max(1,level-window.Down)&&row.Grade<Math.Min(201,level+window.Up)).ToArray();
        // 该品级没有装备时改抽消耗品和材料。
        var chosen=Pick(pool.Where(row=>row.Equipment).ToArray(),random)??Pick(pool.Where(row=>!row.Equipment).ToArray(),random);
        if(chosen?.Template is not {} template)return null;
        bool stackable=template.Kind==LocalItemKind.Stackable;
        var grant=LocalGiftBoxRules.Grant(template,1,now,stackable?0:(uint)random.Next(1,999_999_999));
        if(!stackable&&snapshot.EquipmentGeneration is {DamagedEquipmentRatio:<100} generation)
            grant=grant with {Attributes=grant.Attributes with {Durability=generation.RollInitialDurability(template.MaximumDurability,
                bound=>(ulong)random.NextInt64((long)bound))}};
        return grant;
    }
    private static LocalDungeonDropCandidate? Pick(LocalDungeonDropCandidate[] pool,Random random)
    {
        long total=pool.Sum(row=>(long)row.CreationWeight);
        if(total==0)return null;
        long pick=random.NextInt64(total);
        foreach(var row in pool){if(pick<row.CreationWeight)return row;pick-=row.CreationWeight;}
        return null;
    }
}
