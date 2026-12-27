using System.Collections.Immutable;

namespace Serve100.Game;

public static partial class LocalGiftBoxRules
{
    // Plain C160 carries one source slot and a count, with no selections or per-open attributes.
    // Reserve the full batch before drawing. A cooldown starts once for this request, while
    // consumptions and day/week counters apply to every opened box.
    private static void ValidateBatch(LocalItemAsset source,LocalGiftBoxDefinition definition,uint count)
    {
        if(count is <2 or >4096||!definition.RandomUse||count>source.Count)throw Refusal("礼盒数量不足或不支持批量打开。");
    }

    // 可堆叠物品和余额合并成一行，装备、装扮和宠物逐件发放。
    private static ImmutableArray<LocalGiftBoxReward> MergeBatch(ImmutableArray<LocalGiftBoxReward> draws)
    {
        var merged=ImmutableArray.CreateBuilder<LocalGiftBoxReward>();
        merged.AddRange(draws.Where(r=>!Merges(r)));
        foreach(var group in draws.Where(Merges).GroupBy(reward=>reward.TemplateId))
        {
            var first=group.First();
            long count=group.Sum(reward=>(long)reward.Count);
            if(count>int.MaxValue)throw Refusal("一次打开的奖励过多，请减少数量。");
            merged.Add(first with {Count=(uint)count,Broadcast=group.Any(reward=>reward.Broadcast),Wallet=first.Wallet is {} wallet?new(wallet.Gold>0?count:0,wallet.Coin>0?count:0,EventCera:wallet.EventCera>0?count:0):null});
        }
        return merged.ToImmutable();
    }
    private static bool Merges(LocalGiftBoxReward reward)=>reward.Wallet is not null||reward.Contract||reward.Template is {Kind:LocalItemKind.Stackable};
}
