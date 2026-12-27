using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

// Transient client presentation state. Never use these keys as pickup receipts.
// Native 998060 records full/revisit entry; 98eb11/958230 reset the current
// room/layer projection only after a full map has finished loading.
internal static class Cn110GroundProjection
{
    private sealed class Projection
    {
        public QuestAdventureState? Run;
        public bool Revisit;
        public readonly HashSet<uint> Presented = new();
    }

    private static readonly ConditionalWeakTable<GameConnectionState, Projection> Connections = new();

    private static Projection For(GameConnectionState connection, QuestAdventureState run)
    {
        var state = Connections.GetOrCreateValue(connection);
        if (!ReferenceEquals(state.Run, run))
        {
            state.Run = run;
            state.Revisit = false;
            state.Presented.Clear();
        }
        return state;
    }

    public static void Installing(GameConnectionState connection, QuestAdventureState run, bool revisit)
        => For(connection, run).Revisit = revisit;

    public static void Loaded(GameConnectionState connection, QuestAdventureState run)
    {
        var state = For(connection, run);
        if (state.Revisit) return;
        state.Presented.RemoveWhere(key => !run.Drops.TryGetValue(key, out var drop) ||
            (drop.Room == run.Room && run.DropLayers.GetValueOrDefault(key, -1) == run.Layer));
    }

    public static bool NeedsReplay(GameConnectionState connection, QuestAdventureState run, uint key)
        => !For(connection, run).Presented.Contains(key);

    public static void Sent(GameConnectionState connection, QuestAdventureState run,
        IEnumerable<DungeonDropCn115.Drop> drops)
    {
        // A failed Send never reaches here. A stale async completion must not
        // replace the new run's presentation state after character/scene changes.
        if (!ReferenceEquals(connection.QuestAdventure, run)) return;
        var state = For(connection, run);
        foreach (var drop in drops) state.Presented.Add(drop.Key);
    }
}
