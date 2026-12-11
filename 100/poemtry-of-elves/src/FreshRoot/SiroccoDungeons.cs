using System;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

// Sirocco raid guide/squad mode (希洛克团本引导/小队模式) DATA ONLY.
// Kind 10 (kind 8 is Ozma, kind 9 is Prey). Guide dungeons 100000231-246 (phase 1) and
// 100000261-275 (phase 2), layouts/rooms from PVF guide .dgn
// [map specification] (dungeon/kcontents2/siroco_raid_guide/phase1|2/),
// boss codes from monster.lst guide dirs (109011xxx/109012xxx).
// Normal rooms are empty (Oculus mode-3 precedent: only the boss room
// carries monsters); boss-room codes flagged 未证实/推断 in the JSON
// BossNote fields are NOT verified — see sirocco-flow-20261207.md §8.
// NOT WIRED: the guide-mode start op is unverified (no START_SIROCCO op
// exists in S100 or in the S4 client handler table; the semi-raid start
// ops 1644/1736/1816 are Fiend/Oculus/Exile-specific), and there is no
// Sirocco raid channel in channel_info_s100.etc (only the conquest
// channel group 110). Entry()/Allows() below are the data layer only;
// no create/start path sets SpecialRunKind=9 yet.
public static class SiroccoDungeons
{
    public const byte Kind = 10;
    public const int MinLevel = 100;
    public const int CoinLimit = 4; // .dgn [coin limit] 4 (all 31 guide dungeons)
    public const int Phase1Seconds = 2400; // 40 min (guides)
    public const int Phase2Seconds = 2400; // 40 min (guides)
    public const int BreakSeconds = 300; // 5 min standby between phases (guides)

    public static bool IsRaidDungeon(uint id) =>
        id is >= 100000231u and <= 100000246u or >= 100000261u and <= 100000275u;

    public static bool IsPhase1(uint id) => id is >= 100000231u and <= 100000246u;
    public static bool IsPhase2(uint id) => id is >= 100000261u and <= 100000275u;

    public static uint Entry(byte kind, ushort mode) => kind == 10 ? 100000231u : 0u;

    public static bool Allows(byte kind, ushort mode, uint id) => kind == 10 && IsRaidDungeon(id);

    public static readonly Lazy<SpecialDungeons.Layout[]> Layouts = new(() =>
    {
        using var f = typeof(SiroccoDungeons).Assembly.GetManifestResourceStream("FreshRoot.sirocco-raid-layouts.json")!;
        return JsonSerializer.Deserialize<SpecialDungeons.Layout[]>(f)!;
    });

    public static SpecialDungeons.Layout Find(uint id) => Layouts.Value.FirstOrDefault(l => l.Id == id);

    internal static void LoadRooms()
    {
        using var f = typeof(SiroccoDungeons).Assembly.GetManifestResourceStream("FreshRoot.sirocco-raid-rooms.json")!;
        foreach (var r in JsonSerializer.Deserialize<SiroccoChallengeDungeons.SpecialRoom[]>(f)!)
            Packets.RegisterStartMapRoom(r.Id, r.X, r.Y, r.Monsters);
    }
}
