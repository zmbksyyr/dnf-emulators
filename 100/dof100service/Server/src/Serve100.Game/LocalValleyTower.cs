using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>亡者峡谷 gate100 目录里的入口类型。显示名称只来自服务端 PVF。</summary>
public enum LocalValleyTowerKind : byte
{
    Dazzlement = 1,
    EndlessAltar = 2,
    UltimateAltar = 3,
}

/// <summary>gate100 高层目录条目。只有静态楼层能被通用副本加载器完整构造时才可进入;
/// 其余条目只用于目录与诊断,不授予选择或进入许可。</summary>
public sealed record LocalValleyTowerEntry(uint Id, LocalValleyTowerKind Kind, string Name, byte MinimumLevel, byte BasisLevel,
    ImmutableArray<uint> MapIds, string UnsupportedReason)
{
    public bool Enterable => UnsupportedReason.Length == 0;
}

/// <summary>亡者峡谷(世界100)中眩惑之塔与祭坛的静态规则。这里只覆盖能被现有通用
/// 副本流程承载的眩惑之塔首层;祭坛的波次生成时间线不在本规则内,目录列出但拒绝进入。</summary>
public static class LocalValleyTowerRules
{
    public const int Gate = 100;
    public const uint Dazzlement = 7601;
    public const uint EndlessAltar = 11006;
    public const uint UltimateAltar = 11007;
    public const byte DazzlementMinimumLevel = 95;
    public const string DazzlementIssue = "";
    public const string EndlessAltarIssue = "Altar blood wave spawns are not supported by the generic dungeon loader";
    public const string UltimateAltarIssue = "Altar ultimate phase spawns are not supported by the generic dungeon loader";

    public static readonly ImmutableArray<uint> DirectoryIds = [Dazzlement, EndlessAltar, UltimateAltar];

    public static bool Known(uint id) => id is Dazzlement or EndlessAltar or UltimateAltar;
    public static bool Enterable(uint id) => id == Dazzlement;
    public static string Issue(uint id) => id switch
    {
        EndlessAltar => EndlessAltarIssue,
        UltimateAltar => UltimateAltarIssue,
        Dazzlement => DazzlementIssue,
        _ => "Unknown valley dungeon",
    };
    // 通用流程当前只接受单人选择;祭坛目录条目永不通过该检查。
    public static bool Allowed(LocalCharacter character, uint id) => Enterable(id) && character.Gameplay.Initialized
        && character.Level >= DazzlementMinimumLevel;
}
