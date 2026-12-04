using System.Collections.Immutable;

namespace Serve100.Infrastructure.Resources;

public sealed record LocalAradArea(byte Index, byte Type, ushort RequiredLevel, ImmutableArray<string> DesignatedGroups, ImmutableArray<LocalAradRewardTier> Rewards, byte RewardConditionBlind);
