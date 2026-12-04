using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAradState(uint AbilityPoints, ImmutableArray<ushort> AbilityRanks, ImmutableDictionary<int, string> Presets, string? DailyClaim, uint GoldPickCount = 0u, bool FirstGemBoxUsed = false, uint GrowthCapsules = 0u, ImmutableArray<byte> WeeklyConfig = default(ImmutableArray<byte>), ImmutableDictionary<uint, string>? ConquestRuns = null, ImmutableDictionary<uint, int>? DungeonClears = null, bool RubiesSeeded = false, ImmutableDictionary<uint, int>? Items = null, ImmutableDictionary<uint, int>? CharacterRewardLevels = null, ImmutableDictionary<uint, int>? MercenaryRewardLevels = null, ImmutableArray<LocalAradMercenary> Mercenaries = default(ImmutableArray<LocalAradMercenary>), ImmutableDictionary<uint, ulong>? CharacterExperience = null, ImmutableDictionary<string, int[]>? ConquestRest = null, ImmutableDictionary<uint, int>? ConquestClaims = null, bool CapsuleSeeded = false, bool RubyTopUpSeeded = false, ImmutableDictionary<uint, ulong>? MasteryExperience = null)
{
	public static LocalAradState Empty => new LocalAradState(0u, ImmutableArray.Create((ushort)0, (ushort)0, (ushort)0, (ushort)0), ImmutableDictionary<int, string>.Empty, null, 0u, FirstGemBoxUsed: false, 0u, ImmutableArray<byte>.Empty, null, null, RubiesSeeded: false, null, null, null, ImmutableArray<LocalAradMercenary>.Empty, null, null, null, false, false, null);
}
