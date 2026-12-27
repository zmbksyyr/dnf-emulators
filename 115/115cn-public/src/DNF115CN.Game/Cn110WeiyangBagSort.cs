namespace DNF115CN.Game.Protocol;

internal static class Cn110WeiyangBagSort
{
    // C20, space 47. End is exclusive. Equipped items start at slot 200.
    internal static (int First, int End)? Window(byte category) => category switch
    {
        20 => (0, 100),
        21 => (100, 200),
        _ => null
    };
}
