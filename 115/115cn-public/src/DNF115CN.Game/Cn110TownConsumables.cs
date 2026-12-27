#nullable enable
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

internal static class Cn110TownConsumables
{
    public static bool IsOwl(PvfContentRecord? item) => item != null && (item.Id, item.Path.ToLowerInvariant()) is
        (51, "stackable/cash/owl_unlimited.stk") or (2660234, "stackable/cash/owl_new_unlimited.stk");
}
