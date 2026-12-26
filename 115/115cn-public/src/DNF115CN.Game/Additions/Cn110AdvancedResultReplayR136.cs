#nullable enable
using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Rehydrates the current result-room death view from the durable special-dungeon run.
/// The existing advanced-result flow then deliberately reintroduces only actors that
/// still carry this character's unpicked drops and replays their death/drop packet.
/// </summary>
internal static class Cn110AdvancedResultReplayR136
{
    internal static void RestoreCurrentDeaths(
        QuestAdventureState state,
        IReadOnlyDictionary<(int Room, int Layer), HashSet<ushort>> durableDeaths)
    {
        HashSet<ushort> current = state.Dead;
        current.Clear();
        if (durableDeaths.TryGetValue((state.Room, state.Layer), out HashSet<ushort>? actors))
            current.UnionWith(actors);
    }
}
