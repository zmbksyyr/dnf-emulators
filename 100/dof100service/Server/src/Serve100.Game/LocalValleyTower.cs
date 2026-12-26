using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>亡者峡谷 gate100 目录里的入口类型。显示名称只来自服务端 PVF。</summary>
public enum LocalValleyTowerKind : byte
{
    Dazzlement = 1,
    EndlessAltar = 2,
    UltimateAltar = 3,
}

/// <summary>gate100 的塔与祭坛资源目录。MapIds 包含所有可选场景。</summary>
public sealed record LocalValleyTowerEntry(uint Id, LocalValleyTowerKind Kind, string Name, byte MinimumLevel, byte BasisLevel,
    ImmutableArray<uint> MapIds, string UnsupportedReason)
{
    public bool Enterable => UnsupportedReason.Length == 0;
}

public static class LocalValleyTowerRules
{
    public const int Gate=100;
    public const uint Dazzlement=7601,EndlessAltar=11006,UltimateAltar=11007;
    public const byte DazzlementMinimumLevel=95;
    public const string DazzlementIssue="";
    public static readonly ImmutableArray<uint> DirectoryIds=[Dazzlement,EndlessAltar,UltimateAltar];
    public static bool Known(uint id)=>id==Dazzlement||LocalAltarRules.Supported(id);
    public static bool Enterable(uint id)=>Known(id);
    public static string Issue(uint id)=>Known(id)?"":"Unknown valley dungeon";
    public static bool Allowed(LocalCharacter character,uint id)=>Known(id)&&character.Gameplay.Initialized
        &&character.Level>=(id switch {EndlessAltar=>60,UltimateAltar=>65,_=>DazzlementMinimumLevel});
}
