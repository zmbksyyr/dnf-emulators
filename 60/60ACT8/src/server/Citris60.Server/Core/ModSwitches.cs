namespace Citris60.Server;

/// <summary>
/// WebGM「MOD 开关」键位与关联副本常量（持久化在存档库 dnf_mod_switch 表）。
/// </summary>
public static class ModSwitches
{
    /// <summary>极限祭坛（无尽祭坛 / 血色副本）显示与准入开关。</summary>
    public const string ExtremeAltar = "extreme_altar";

    // s290：6 张 ACT8 世界地图里被 // 注释掉的隐藏副本（默认关闭，保持原版行为）。
    public const string GoblinKingdom = "goblin_kingdom";     // 62 异次元裂缝
    public const string ActiveSkyCastle = "active_skycastle"; // 63 异次元裂缝
    public const string RanjerusDogs = "ranjerus_dogs";       // 64 异次元裂缝
    public const string Noirpera = "noirpera";                 // 1502 诺伊佩拉
    public const string GblHatchery = "gbl_hatchery";          // 112 GBL与暴戾搜捕团
    public const string Southerndale = "southerndale";         // 100 GBL与暴戾搜捕团

    // s300：诺斯玛尔 3 张 ACT8 废案副本（dungeon.lst 里 //101-103，无 [name]，无官方中文名）——「Grim」= 暴戾搜捕团。
    public const string GrimLow = "grim_low";                  // 101/102/103 诺斯玛尔·暴戾搜捕团隐藏副本

    // s310：老版本隐藏副本（PVF 补登进 dungeon.lst，默认关闭）。
    public const string GrimCave = "grim_cave";                // 104 吞噬之穴（旧版南部溪谷 grim01）
    public const string OldSkyCastle = "old_skycastle";        // 105~109、113 旧天空之城 6 图（亚蒙/塞帕/奥申 上下层）

    /// <summary>极限祭坛地下城 ID（dungeon/towers/towerofbloodyfight4.dgn：[blood dungeon] 1）。</summary>
    public const ushort ExtremeAltarDungeonId = 11006;

    /// <summary>亡者峡谷世界地图 ID（worldmap/worldmap.lst：100 -> Towers.wdm）。</summary>
    public const ushort ExtremeAltarWorldMap = 100;

    public const ushort GoblinKingdomDungeonId = 62;
    public const ushort ActiveSkyCastleDungeonId = 63;
    public const ushort RanjerusDogsDungeonId = 64;
    public const ushort NoirperaDungeonId = 1502;
    public const ushort GblHatcheryDungeonId = 112;
    public const ushort SoutherndaleDungeonId = 100;

    // s300：诺斯玛尔 grim_low 三张废案副本（dungeon/village/grim_low/Grim02..04.dgn）。
    public const ushort GrimLowDungeonId2 = 101;
    public const ushort GrimLowDungeonId3 = 102;
    public const ushort GrimLowDungeonId4 = 103;

    // s310：吞噬之穴（dungeon/village/grim_low/grim01.dgn）与旧天空之城 6 图（dungeon/act2/*.dgn）。
    public const ushort GrimCaveDungeonId = 104;
    public const ushort OldSkyAmonLow = 105;
    public const ushort OldSkyAmonHigh = 106;
    public const ushort OldSkySepaLow = 107;
    public const ushort OldSkySepaHigh = 108;
    public const ushort OldSkyOceanLow = 109;
    public const ushort OldSkyOceanHigh = 113;

    /// <summary>副本 ID → MOD 开关 key（入图拦截、客户端显隐共用）。</summary>
    private static readonly (ushort DungeonId, string Key)[] DungeonSwitches =
    [
        (ExtremeAltarDungeonId, ExtremeAltar),
        (GoblinKingdomDungeonId, GoblinKingdom),
        (ActiveSkyCastleDungeonId, ActiveSkyCastle),
        (RanjerusDogsDungeonId, RanjerusDogs),
        (NoirperaDungeonId, Noirpera),
        (GblHatcheryDungeonId, GblHatchery),
        (SoutherndaleDungeonId, Southerndale),
        (GrimLowDungeonId2, GrimLow),
        (GrimLowDungeonId3, GrimLow),
        (GrimLowDungeonId4, GrimLow),
        (GrimCaveDungeonId, GrimCave),
        (OldSkyAmonLow, OldSkyCastle),
        (OldSkyAmonHigh, OldSkyCastle),
        (OldSkySepaLow, OldSkyCastle),
        (OldSkySepaHigh, OldSkyCastle),
        (OldSkyOceanLow, OldSkyCastle),
        (OldSkyOceanHigh, OldSkyCastle),
    ];

    /// <summary>全部 MOD 开关 key（act8qol mod_state_all 一次拉取用，s298；s300 加 grim_low；s310 加 grim_cave/old_skycastle）。</summary>
    public static readonly string[] AllKeys =
    [
        ExtremeAltar, GoblinKingdom, ActiveSkyCastle, RanjerusDogs, Noirpera, GblHatchery, Southerndale, GrimLow, GrimCave, OldSkyCastle,
    ];

    public static bool IsKnown(string? key)
    {
        if (string.IsNullOrEmpty(key))
            return false;
        foreach (string known in AllKeys)
        {
            if (string.Equals(known, key, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>s305：101/102/103（grim_low 三张废案副本）—— 无 dungeon_permissions 记录，入图时豁免难度解锁校验，直接按所选难度（0..3）进入。</summary>
    public static bool IsGrimLowDungeon(ushort dungeonId)
        => dungeonId == GrimLowDungeonId2 || dungeonId == GrimLowDungeonId3 || dungeonId == GrimLowDungeonId4;

    /// <summary>s310：101~109、113（隐藏副本全家：grim_low 三图 + 吞噬之穴 + 旧天空之城 6 图）—— 同样无 dungeon_permissions 记录，豁免难度解锁校验。</summary>
    public static bool IsHiddenDungeonExempt(ushort dungeonId)
        => IsGrimLowDungeon(dungeonId) || (dungeonId >= 104 && dungeonId <= 109) || dungeonId == OldSkyOceanHigh;

    /// <summary>若该副本受 MOD 开关管理，返回对应开关 key。</summary>
    public static bool TryGetDungeonSwitch(ushort dungeonId, out string key)
    {
        foreach (var (id, known) in DungeonSwitches)
        {
            if (id == dungeonId)
            {
                key = known;
                return true;
            }
        }
        key = string.Empty;
        return false;
    }
}