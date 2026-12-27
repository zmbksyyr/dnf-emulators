using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

internal static class Cn110GrowthRewardReplayR65
{
    internal static bool IsCommitted(ActivityClaimStatus status) =>
        status is ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed;

    internal static bool CanReplayMission(bool claimed, string reward, uint item) =>
        claimed && reward == "real" && item != 0;

    internal static bool CanReplayBook(uint claimedMask, uint tier) =>
        tier < 32 && (claimedMask & (1u << (int)tier)) != 0;
}
