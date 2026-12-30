namespace DNF115CN.Persistence;

public sealed record NpcFavorRecord(uint Npc, uint Point, int GiftDay, byte DailyCount, byte[] Colors, long Revision);
