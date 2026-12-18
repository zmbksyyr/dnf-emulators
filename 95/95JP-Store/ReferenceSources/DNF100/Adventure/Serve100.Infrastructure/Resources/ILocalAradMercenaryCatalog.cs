using System;
using System.Collections.Immutable;

namespace Serve100.Infrastructure.Resources;

public interface ILocalAradMercenaryCatalog
{
	ImmutableArray<int> GradeWeights { get; }

	ImmutableArray<int> DuplicateCapsules { get; }

	ImmutableDictionary<string, LocalAradPick> Picks { get; }

	int WeeklyGoldPicks { get; }

	uint DailyTokenItem { get; }

	int DailyTokenCount { get; }

	ImmutableArray<int> LevelRewards { get; }

	ImmutableArray<int> Antievil { get; }

	int LevelAntievil { get; }

	ImmutableDictionary<string, ImmutableArray<uint>> PickItems { get; }

	byte RollGrade(Random random);
}
