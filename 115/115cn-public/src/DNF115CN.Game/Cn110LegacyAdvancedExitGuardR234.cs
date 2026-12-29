namespace DNF115CN.Game;

/// <summary>
/// Prevents a durable earned result from being closed before its current
/// connection has received the corresponding inventory/result projection.
/// </summary>
public static class Cn110LegacyAdvancedExitGuardR234
{
    public static bool CanExitEarnedResult(bool earnedResult, bool delivered)
        => !earnedResult || delivered;
}
