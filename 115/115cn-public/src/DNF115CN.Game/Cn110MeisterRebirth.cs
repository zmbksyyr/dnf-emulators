using System.Linq;

namespace DNF115CN.Game.Protocol;

public static class Cn110MeisterRebirth
{
    // Native dc9020 and its two predicates dcaea0/dcaec0.
    public static bool IsVehicleRoom(int paidPhase, PvfMeisterPhaseProfile[] profiles,
        uint dungeon, uint map, PvfMeisterCatalog.Cell position)
    {
        if (paidPhase != 0) return false;
        var phase = profiles.SingleOrDefault(p => p.Phase == paidPhase);
        return phase != null && phase.Profile.Id == dungeon && phase.Profile.Rooms.Any(room =>
            room.Map.MapId == map && MeisterBattle.Cell(room) == position);
    }
}
