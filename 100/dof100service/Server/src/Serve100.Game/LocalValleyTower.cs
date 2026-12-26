using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>亡者峡谷 gate100 目录里的入口类型。显示名称只来自服务端 PVF。</summary>
public enum LocalValleyTowerKind : byte
{
    Dazzlement = 1,
    EndlessAltar = 2,
    UltimateAltar = 3,
    Grave = 4,
    Grief = 5,
}

/// <summary>gate100 高层目录条目。</summary>
public sealed record LocalValleyTowerEntry(uint Id, LocalValleyTowerKind Kind, string Name, byte MinimumLevel, byte BasisLevel,
    ImmutableArray<uint> MapIds, string UnsupportedReason)
{
    public bool Enterable => UnsupportedReason.Length == 0;
}

/// <summary>亡者峡谷(世界100)各塔和祭坛的准入规则。进场后的流程由 LocalValleyTowerExecutor 负责。</summary>
public static class LocalValleyTowerRules
{
    public const int Gate = 100;
    public const uint Dazzlement = 7601;
    public const uint EndlessAltar = 11006;
    public const uint UltimateAltar = 11007;
    public const byte DazzlementMinimumLevel = 95;
    /// <summary>etc/dungeonetc/dungeonincountinfo.etc：两座祭坛各自每天三次，互不占用。</summary>
    public const int AltarDailyEntries = 3;

    public static readonly ImmutableArray<uint> DirectoryIds = [Dazzlement, EndlessAltar, UltimateAltar];

    public static bool Known(uint id) => id is Dazzlement or EndlessAltar or UltimateAltar;
    public static bool Altar(uint id) => id is EndlessAltar or UltimateAltar;
    public static bool Enterable(uint id) => Known(id);
    public static byte MinimumLevel(uint id) => id switch
    {
        Dazzlement => DazzlementMinimumLevel,
        EndlessAltar => 60,
        UltimateAltar => 65,
        _ => throw new InvalidDataException("Unknown valley dungeon"),
    };
    public static bool Allowed(LocalCharacter character, uint id) => Known(id) && character.Gameplay.Initialized
        && character.Level >= MinimumLevel(id);
    /// <summary>由本模块自己开局的入口。悲叹之塔的入场仍走普通选图事务。</summary>
    public static bool Owned(uint id) => Known(id) || id == LocalGraveRules.Dungeon;
}
