using System.Globalization;

namespace DNF115CN.Game.Protocol;

internal static class Cn110DefaultSpecReceiptR72
{
    internal const string OrdinaryContent = "ordinary";
    internal const string QuestContent = "quest";

    internal static string? DungeonRun(QuestAdventureState state) =>
        string.IsNullOrWhiteSpace(state.RunId) || state.RunId.Length > 128
            ? null
            : state.RunId;

    internal static string QuestRun(uint quest) =>
        quest.ToString(CultureInfo.InvariantCulture);
}
