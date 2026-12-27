namespace DNF115CN.Game.Protocol;

/// <summary>
/// Prevents a recruitment-only Diregie lobby from being presented as a
/// playable raid.  CN110 owns a separate runtime snapshot and dispatcher;
/// opening C656 without that module leaves the client in a dead-end lobby.
/// </summary>
public static class Cn110SoloRaidRuntimeGateR1728
{
    public const string DiregieUnavailableNotice =
        "狄瑞吉战斗运行时仍在补齐；允许先创建攻坚队。";

    public static bool CanCreate(byte raid, bool runtimeRegistered, bool singlePlayer = false) =>
        raid != PvfDiregieCatalog.RaidId || runtimeRegistered || singlePlayer;
}
