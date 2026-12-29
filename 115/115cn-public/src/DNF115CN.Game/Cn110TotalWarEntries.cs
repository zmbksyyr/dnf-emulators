using System;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn110TotalWarEntries
{
    public static byte[] Build(SqliteSpecialDungeonStore counters, SpecialDungeonOwner owner, int dungeon, string week, int limit)
    {
        int used = counters.Usage(owner.Account, owner.Character, TotalWarRunStore.Content, week, "entry", -1);
        return AsrahanPreCn115.EntryCounts(dungeon, (byte)Math.Clamp((long)limit - used, 0L, byte.MaxValue));
    }
}
