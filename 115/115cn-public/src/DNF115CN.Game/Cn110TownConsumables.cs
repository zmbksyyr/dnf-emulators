#nullable enable
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

internal static class Cn110TownConsumables
{
    public static bool IsOwl(PvfContentRecord? item) => item != null && (item.Id, item.Path.ToLowerInvariant()) is
        (51, "stackable/cash/owl_unlimited.stk") or (2660234, "stackable/cash/owl_new_unlimited.stk");

    public static bool IsExpertTownPotion(PvfContentRecord item) => (item.Id, item.Path.ToLowerInvariant()) is
        (490711012, "stackable/cash/chn_490711012.stk") or (490711260, "stackable/cash/chn_490711260.stk");
}
