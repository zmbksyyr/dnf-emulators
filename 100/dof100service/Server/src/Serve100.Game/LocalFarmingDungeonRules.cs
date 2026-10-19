using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>Prepared farming identities; challenge entries are separate resources,
/// not aliases of the ordinary daily special-card entitlement.</summary>
public static class LocalFarmingDungeonRules
{
    public static ImmutableArray<uint> OrdinaryIds {get;}=[100000002,100000176,100000177,100000178,100000179,100000180,100000181];
    public static ImmutableArray<uint> ChallengeIds {get;}=[100000214,100000212,100000215,100000199,100000209,100000210,100000211];
    public static bool Supported(uint id)=>OrdinaryIds.Contains(id)||ChallengeIds.Contains(id);
    public static bool Challenge(uint id)=>ChallengeIds.Contains(id);
    public static int Gate(uint id)=>Supported(id)?id is 100000002 or 100000214?183:184
        :throw new InvalidDataException("Unknown farming dungeon identity");
}
