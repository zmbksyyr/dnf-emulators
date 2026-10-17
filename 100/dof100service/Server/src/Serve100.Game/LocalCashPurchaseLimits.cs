namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    public System.Collections.Immutable.ImmutableDictionary<uint,LocalCashPurchaseCount> CharacterCashPurchases { get; init; }
        =System.Collections.Immutable.ImmutableDictionary<uint,LocalCashPurchaseCount>.Empty;
}

public static class LocalCashPurchaseLimits
{
    // Existing server calendar policy, shared with fatigue and daily item deletion.
    public static long DayStart(DateTimeOffset now)
    {
        var local=now.ToOffset(TimeSpan.FromHours(8));
        var reset=new DateTimeOffset(local.Year,local.Month,local.Day,6,0,0,local.Offset);
        return (local<reset?reset.AddDays(-1):reset).ToUnixTimeSeconds();
    }

    // Local server weekly shop policy: Thursday 06:00, China Standard Time.
    public static long WeekStart(DateTimeOffset now)
    {
        var local=now.ToOffset(TimeSpan.FromHours(8));
        var reset=new DateTimeOffset(local.Year,local.Month,local.Day,6,0,0,local.Offset);
        reset=reset.AddDays(-((7+(int)local.DayOfWeek-(int)DayOfWeek.Thursday)%7));
        if(local<reset)reset=reset.AddDays(-7);
        return reset.ToUnixTimeSeconds();
    }
}
