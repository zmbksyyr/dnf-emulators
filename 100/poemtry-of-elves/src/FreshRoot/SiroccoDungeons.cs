using System;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

// Channel 113, V34. Use dungeon.lst ids rather than numeric filename prefixes.
// TrueCoffin_1..3 (maps 862/864/866) resolve to 269..271, not 272..274.
public static class SiroccoDungeons
{
    public const byte Kind = 10;
    public const int MinLevel = 100;
    public const int MemberMax = 16;
    public const long EntryCostItem = 10316036L; // 净化之圣物（普通攻坚）
    public const long EntryCostItemGuide = 10316916L; // 小型净化之圣物（引导/小队）
    public const int EntryCostCount = 1;
    public const int DailyEntryCap = 1;
    public const int WeeklyClearCap = 2;
    public const int CoinLimit = 4;
    public static int CoinLimitFor(uint dungeon)=>dungeon is >=100000231 and <=100000246 or >=100000261 and <=100000274 ? 6 : CoinLimit;
    public const int Phase1Seconds = 2400; // 40 min
    public const int Phase2Seconds = 2400; // 40 min
    public const int BreakSeconds = 300; // 5 min standby between phases

    public static bool IsPhase1(uint id) =>
        id is (>= 100000231u and <= 100000246u) // Normal / Hard
           or (>= 100000387u and <= 100000402u) // Guide
           or (>= 100000447u and <= 100000462u) // Squad (APC)
           or (>= 100000343u and <= 100000358u) or 100000550u; // Hard CHN

    public static bool IsPhase2(uint id) =>
        id is (>= 100000261u and <= 100000274u) // Normal / Hard
           or (>= 100000403u and <= 100000416u) // Guide
           or (>= 100000463u and <= 100000476u) // Squad (APC)
           or (>= 100000359u and <= 100000372u); // Hard CHN

    public static bool IsPhase1Final(uint id) => id is 100000246u or 100000401u or 100000402u or 100000461u or 100000462u or 100000358u;
    public static bool IsPhase2Final(uint id) => id is >=100000269u and <=100000271u or 100000411u or 100000416u or 100000471u or 100000476u or >=100000367u and <=100000369u;

    public static bool IsRaidDungeon(uint id) => IsPhase1(id) || IsPhase2(id);

    public static uint Entry(byte kind, ushort mode) => kind == 10 ? 100000231u : 0u;

    public static bool Allows(byte kind, ushort mode, uint id) => kind == 10 && IsRaidDungeon(id);

    public static readonly Lazy<SpecialDungeons.Layout[]> Layouts = new(() =>
    {
        using var f = PvfAssetCache.Open("FreshRoot.sirocco-raid-layouts.json");
        return JsonSerializer.Deserialize<SpecialDungeons.Layout[]>(f)!;
    });

    public static SpecialDungeons.Layout Find(uint id) => Layouts.Value.FirstOrDefault(l => l.Id == id);

    internal static void LoadRooms()
    {
        using var f = PvfAssetCache.Open("FreshRoot.sirocco-raid-rooms.json");
        foreach (var r in JsonSerializer.Deserialize<SiroccoChallengeDungeons.SpecialRoom[]>(f)!)
            Packets.RegisterStartMapRoom(r.Id, r.X, r.Y, r.Monsters);
    }
}
