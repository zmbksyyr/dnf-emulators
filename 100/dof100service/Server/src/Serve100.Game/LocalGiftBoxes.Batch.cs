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
            ||definition.Usage is {} usage&&(!usage.ConsumeSource||usage.AccumulatedLimit!=0||!usage.AccumulatedRewards.IsDefaultOrEmpty)
            ||definition.RandomPools.Any(pool=>pool.Entries.IsDefaultOrEmpty||pool.Entries.Any(entry=>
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
            merged.Add(first with {Count=(uint)count});
        }
        return merged.ToImmutable();
    }
}
