using System.Collections.Immutable;

namespace Serve100.Infrastructure.Resources;

public interface ILocalAdventureChallengeConditionCatalog
{
	ImmutableArray<LocalChallengeCondition> Conditions { get; }

	LocalChallengeCondition? Find(ushort id);
}
