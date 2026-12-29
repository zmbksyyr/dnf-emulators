using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed record Cn115WeiyangCraftIntent(ushort Operation, byte[] Identity, InventoryCraftState State, string Key);
