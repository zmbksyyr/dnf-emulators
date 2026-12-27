#nullable enable
using System;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed record Cn110FrozenAccessSnapshot(
    Guid Revision,
    DungeonAccessSettings Access,
    DropRateState? DropRates = null);

public sealed partial class QuestAdventureState
{
    public Cn110FrozenAccessSnapshot? FrozenAccess { get; set; }

    internal bool LegacySnapshotMissingFrozenAccess { get; set; }

    internal static Cn110FrozenAccessSnapshot CaptureAccess(Cn115GmDropRules? gmDrops)
    {
        DropRateState? state = gmDrops?.Snapshot;
        if (state == null)
        {
            return new Cn110FrozenAccessSnapshot(Guid.Empty, new DungeonAccessSettings(), null);
        }

        DropRateState? cloned = JsonSerializer.Deserialize<DropRateState>(JsonSerializer.Serialize(state));
        return cloned == null
            ? new Cn110FrozenAccessSnapshot(state.Revision, state.Access with { }, null)
            : new Cn110FrozenAccessSnapshot(cloned.Revision, cloned.Access with { }, cloned);
    }

    internal Cn110FrozenAccessSnapshot FreezeAccess(Cn115GmDropRules? gmDrops) =>
        FrozenAccess ??= CaptureAccess(gmDrops);
}

public sealed partial class Cn115QuestAdventure
{
    private Cn110FrozenAccessSnapshot CaptureOrdinaryFrozenAccess() =>
        QuestAdventureState.CaptureAccess(GmDrops ?? Fatigue?.GmDrops);
}
