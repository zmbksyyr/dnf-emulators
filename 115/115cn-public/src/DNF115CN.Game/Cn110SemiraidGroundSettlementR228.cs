using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game;

/// <summary>
/// Shared personal-ground settlement rules for Exile Mountains and Evildom
/// War.  The run checkpoint is authoritative; this helper adds no wire data.
/// </summary>
public static class Cn110SemiraidGroundSettlementR228
{
    public static bool HasPendingPersonalGround(
        IReadOnlyList<SemiraidRun.GroundDrop> drops,
        long character)
    {
        return drops.Any(drop =>
            drop.Character == character && !drop.PickedSlot.HasValue);
    }
}
