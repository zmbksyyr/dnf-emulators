namespace DNF115CN.Game.Protocol;

public sealed record PvfAdventureEnvelope(string SelectionHex, string InfoHex, string LoadingAckHex, string LoadingResultHex, string ClearHex, string ResultHex, string RewardsHex, string RoomPrefixHex, string RoomTailHex, string RoomStatusHex);
