using System.Collections.Immutable;

namespace Serve100.Game;

public static partial class LocalGiftBoxRules
{
    // Plain C160 carries one source slot and a count, with no selections or per-open attributes.
    // Reserve the full batch before drawing. A cooldown starts once for this request, while
    // consumptions and day/week counters apply to every opened box.
    private static void ValidateBatch(LocalItemAsset source,LocalGiftBoxDefinition definition,uint count)
    {
        if(count is <2 or >4096||count>source.Count||!definition.RandomUse||definition.RandomPools.IsDefaultOrEmpty
            ||source.Template.Kind!=LocalItemKind.Stackable
            ||definition.Usage is {} usage&&(!usage.ConsumeSource||usage.AccumulatedLimit!=0||!usage.AccumulatedRewards.IsDefaultOrEmpty))
            throw new InvalidDataException("Gift batch source or usage is invalid");

        // The revival token always credits exactly one coin per consumed item.
        // Mixed pools and other wallet rewards must not enter the batch path.
        if(definition.RandomPools is [{DrawCount:1,Entries:{IsDefaultOrEmpty:false} entries}]
            &&entries is [{Weight:>0,Reward:{TemplateId:1,Count:1,Template:null,SpecialProduct:null,
                UnavailableReason:null,Wallet:{} wallet} reward}]&&ValidWalletReward(reward,wallet))return;
        if(definition.RandomPools.Any(pool=>pool.Entries.IsDefaultOrEmpty||pool.Entries.Any(entry=>
                entry.Weight>0&&(entry.Reward.Template is not {Kind:LocalItemKind.Stackable}
                ||entry.Reward.SpecialProduct is not null||entry.Reward.Wallet is not null))))
            throw new InvalidDataException("Gift batch requires enough boxes and complete stackable booster rewards");
    }

    private static ImmutableArray<LocalGiftBoxReward> MergeBatch(ImmutableArray<LocalGiftBoxReward> draws)
    {
        var merged=ImmutableArray.CreateBuilder<LocalGiftBoxReward>();
        foreach(var group in draws.GroupBy(reward=>reward.TemplateId))
        {
            var first=group.First();
            long count=group.Sum(reward=>(long)reward.Count);
            if(count>int.MaxValue||group.Any(reward=>reward.Template!=first.Template||reward.AttachType!=first.AttachType))
                throw new InvalidDataException("Gift batch contains incompatible stack rewards");
            merged.Add(first with {Count=(uint)count,Broadcast=group.Any(reward=>reward.Broadcast),
                Wallet=first.Wallet is {} wallet?wallet with {Coin=count}:null});
        }
        return merged.ToImmutable();
    }
}
