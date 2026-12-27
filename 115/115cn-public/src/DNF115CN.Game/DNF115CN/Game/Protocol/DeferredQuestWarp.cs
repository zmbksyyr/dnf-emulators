namespace DNF115CN.Game.Protocol;

internal sealed record DeferredQuestWarp(long Account, long Character, int Room, int Layer, int Generation, int LifeRequests, byte[] Frame);
