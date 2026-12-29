namespace DNF115CN.Game.Protocol.Handlers;

public sealed record DungeonCharacterLife(long Character, int Generation, bool Dead, ushort X, ushort Y);
