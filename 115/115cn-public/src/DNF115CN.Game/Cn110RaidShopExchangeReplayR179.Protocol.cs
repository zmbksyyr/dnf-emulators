#nullable enable

namespace DNF115CN.Game.Protocol;

internal static class Cn110RaidShopExchangeReplayR179
{
    internal static bool DurableMode(byte mode) => mode == 18;

    internal static bool NeedsWireReceipt(byte mode, bool boundMaterial, int destinationSpace) =>
        destinationSpace == 0 && (boundMaterial || DurableMode(mode));
}
