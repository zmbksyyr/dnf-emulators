using System;
using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAdventureGroupState(string Account, string? GroupName, string? CreatedAtUtc, byte Level, ulong LevelExperience, long CapsuleCharge, int CapsulePeriod, long Revision, ImmutableArray<long> Points, ulong PointExperience)
{
	public ImmutableArray<LocalAdventurePurchaseCount> Purchases { get; set; } = ImmutableArray<LocalAdventurePurchaseCount>.Empty;

	public ImmutableArray<LocalAdventureRepresentative> Representatives { get; set; } = ImmutableArray<LocalAdventureRepresentative>.Empty;

	public ImmutableArray<LocalAdventureCollectionItem> CollectionItems { get; set; } = ImmutableArray<LocalAdventureCollectionItem>.Empty;

	public ushort ChallengeCategory { get; set; }

	public static LocalAdventureGroupState Empty(string account)
	{
		return new LocalAdventureGroupState(account, null, null, 1, 0uL, 0L, 202611, 0L, ImmutableArray.Create((ReadOnlySpan<long>)new long[5] { 0L, 0L, 0L, 0L, 0L }), 0uL);
	}
}
