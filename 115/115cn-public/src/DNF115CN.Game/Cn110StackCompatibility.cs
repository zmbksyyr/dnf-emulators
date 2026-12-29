#nullable enable
using System;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn110StackCompatibility
{
    // Native 1.1.0 RVAs 10cb3f0/10caa90: ignore address, quantity and byte 96
    // (blue lock), while retaining orb level and all other instance metadata.
    public static bool State(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right) =>
        left.Length == 212 && right.Length == 212 &&
        left.Slice(2, 4).SequenceEqual(right.Slice(2, 4)) &&
        left.Slice(10, 86).SequenceEqual(right.Slice(10, 86)) &&
        left.Slice(97, 115).SequenceEqual(right.Slice(97, 115));

    public static bool Items(InventoryItemRecord left, InventoryItemRecord right) =>
        left.Item == right.Item && State(left.State, right.State) &&
        left.Sockets.AsSpan().SequenceEqual(right.Sockets) &&
        left.Auxiliary.AsSpan().SequenceEqual(right.Auxiliary) &&
        left.AvatarSuffix == right.AvatarSuffix &&
        ((left.Fusion == null && right.Fusion == null) ||
         (left.Fusion != null && right.Fusion != null && left.Fusion.AsSpan().SequenceEqual(right.Fusion)));
}
