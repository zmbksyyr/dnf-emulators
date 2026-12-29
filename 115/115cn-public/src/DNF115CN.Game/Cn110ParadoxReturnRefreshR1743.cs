#nullable enable

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    /// <summary>
    /// A dungeon run retains the town id/area it departed from.  Returning from
    /// a Paradox node to that same town therefore is not a location change, but
    /// it still must publish the newly committed ticket/cell state.  Treat an
    /// owned Paradox run as a refresh trigger in addition to a real town move.
    /// </summary>
    private static bool RefreshParadoxTownAfterReturnR1743(
        QuestAdventureState? run, bool locationChanged) =>
        locationChanged || run?.ParadoxBattle != null;
}
