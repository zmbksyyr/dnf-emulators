using System.Collections.Immutable;

namespace Serve100.Game;

public interface IAdventureChallengeCatalog
{
	ImmutableArray<LocalAdventureChallenge> Challenges { get; }
}
