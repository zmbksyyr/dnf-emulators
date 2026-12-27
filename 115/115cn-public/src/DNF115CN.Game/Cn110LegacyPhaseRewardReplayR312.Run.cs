#nullable enable
using System;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class RaidRun
{
    /// <summary>
    /// Reuses only an exact, durable R168 acknowledgement for the current
    /// intermediate result generation.  The committed reward is immutable in
    /// the run checkpoint, so no reward formula or packet field is inferred.
    /// </summary>
    internal bool PhaseRewardDeliveredR312(long account, long character)
    {
        if (State != Status.Intermission || !ResultStartedAt.HasValue)
            return false;

        Member? member = Find(character);
        if (member is null || member.Account != account || member.Expired ||
            released.Contains(character) || !RewardEligible(character, PhaseIndex))
            return false;

        PhaseReward? reward = RewardFor(PhaseIndex);
        if (reward is null || !reward.Committed ||
            !deliveryR168.TryGetValue(character, out Cn110LegacyRaidMemberDeliveryR168? marker))
            return false;

        return marker.Account == account && marker.Phase == PhaseIndex &&
               marker.ResultStartedUnixMilliseconds == ResultStartedAt.Value.ToUnixTimeMilliseconds() &&
               marker.ResultProcess is { Length: 32 } && marker.ResultConnection > 0;
    }
}
