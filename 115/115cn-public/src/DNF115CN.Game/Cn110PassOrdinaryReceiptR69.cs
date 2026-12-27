namespace DNF115CN.Game.Protocol;

internal static class Cn110PassOrdinaryReceiptR69
{
    internal const string Content = "ordinary";

    internal static bool Eligible(QuestAdventureProfile profile, int recommendedMinimumLevel) =>
        profile.Ordinary && profile.MinimumLevel >= recommendedMinimumLevel;
}
