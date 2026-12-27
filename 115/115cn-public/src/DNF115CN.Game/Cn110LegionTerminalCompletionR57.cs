#nullable enable
using System;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Stable completion identities for the seven authored legion content families.
/// These keys are emitted only after the durable award and final result delivery.
/// </summary>
internal static class Cn110LegionTerminalCompletionR57
{
    public const string Ispins = "legion-ispins";
    public const string DimensionCloister = "legion-dimension-cloister";
    public const string DuskyIsland = "legion-dusky-island";
    public const string ForestNormal = "legion-forest-awakening-normal";
    public const string ForestHard = "legion-forest-awakening-hard";
    public const string Venus = "legion-venus";
    public const string Apocalypse = "legion-apocalypse";

    public static string For(string content) => content switch
    {
        "Ispins" => Ispins,
        "Dimension Cloister" => DimensionCloister,
        "DuskyIsland" => DuskyIsland,
        "ForestOfAwakeningNormal" => ForestNormal,
        "ForestOfAwakeningHard" => ForestHard,
        "Venus Legion" => Venus,
        "Apocalypse" => Apocalypse,
        _ => throw new ArgumentOutOfRangeException(nameof(content), content, "Unknown legion content family")
    };
}
