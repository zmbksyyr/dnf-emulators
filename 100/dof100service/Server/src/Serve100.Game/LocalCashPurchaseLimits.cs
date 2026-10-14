namespace Serve100.Game;

public static class LocalCashPurchaseLimits
{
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
