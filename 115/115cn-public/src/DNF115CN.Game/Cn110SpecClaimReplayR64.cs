namespace DNF115CN.Game.Protocol;

internal static class Cn110SpecClaimReplayR64
{
    // A non-final loop resets Count to zero when its claim commits. A final loop
    // keeps the completed count. Any positive partial count belongs to a later
    // loop and must not be mistaken for a lost reply from the previous claim.
    internal static bool CanReplay(int count, int claimed, int goal, int loops) =>
        claimed > 0 && goal > 0 && loops > 0 &&
        (claimed >= loops ? count >= goal : count == 0);

    internal static string Key(bool characterScoped, long character, int spec,
        string period, int claimed) =>
        $"{(characterScoped ? $"c{character}:" : "")}spec:{spec}:{period}:{claimed}";
}
