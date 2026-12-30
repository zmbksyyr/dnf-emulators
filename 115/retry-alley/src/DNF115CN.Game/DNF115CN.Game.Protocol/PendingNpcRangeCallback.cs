namespace DNF115CN.Game.Protocol;

public sealed record PendingNpcRangeCallback(long Character, ushort Quest, uint Town, uint Area, byte[] Frame);
