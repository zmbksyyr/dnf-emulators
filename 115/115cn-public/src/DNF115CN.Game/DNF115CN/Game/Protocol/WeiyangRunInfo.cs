using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed record WeiyangRunInfo(InventoryItemRecord Compass, int Floor, byte CommonCount, byte FollowerCount, uint UnverifiedTail);
