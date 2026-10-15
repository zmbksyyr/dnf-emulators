using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalArcadeDefinition(byte Difficulty,int Rounds,int MaximumRevives,
    ImmutableHashSet<uint> Opponents,string SourceHash);

public interface ILocalArcadeCatalog
{
    LocalArcadeDefinition? Get(LocalCharacter character,byte difficulty);
}
