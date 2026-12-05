namespace DfoServer.Game.Joust;

internal enum JoustPhase
{
    Closed,
    Betting,
    Closing,
    QuarterFinal,
    SemiFinal,
    Final,
    ResultReview,
    Settled
}

// 官方赛程（客户端指引页同款）：每日 10 点至 24 点每隔两小时一期共 8 期。
// 每期时间轴：0-90 分竞猜、90-100 分投币结算、100 分竞技开始、110 分最终结算。
internal readonly record struct JoustTimeline(ushort Round, JoustPhase Phase, byte Stage, byte State)
{
    public const int RoundMinutes = 120;
    public const int FirstRoundMinuteOfDay = 10 * 60;
    public const int RoundsPerDay = 8;
    public static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);

    public static (long Day, int Slot, int Elapsed) Split(DateTimeOffset now)
    {
        var local = now.ToOffset(BeijingOffset);
        int minuteOfDay = local.Hour * 60 + local.Minute;
        var day = local.Ticks / TimeSpan.TicksPerDay;
        int slot;
        int elapsed;
        if (minuteOfDay >= FirstRoundMinuteOfDay)
        {
            slot = Math.Min(RoundsPerDay - 1, (minuteOfDay - FirstRoundMinuteOfDay) / RoundMinutes);
            elapsed = minuteOfDay - (FirstRoundMinuteOfDay + slot * RoundMinutes);
        }
        else
        {
            // 24 点场（slot 7）跨午夜延续到次日凌晨 2 点。
            day -= 1;
            slot = RoundsPerDay - 1;
            elapsed = minuteOfDay + 24 * 60 - (FirstRoundMinuteOfDay + slot * RoundMinutes);
        }
        return (day, slot, elapsed);
    }

    public static ushort RoundNumberAt(DateTimeOffset now)
    {
        var (day, slot, _) = Split(now);
        return unchecked((ushort)(day * RoundsPerDay + slot));
    }

    public static JoustTimeline At(DateTimeOffset now)
    {
        var (day, slot, elapsed) = Split(now);
        ushort round = unchecked((ushort)(day * RoundsPerDay + slot));
        return elapsed switch
        {
            < 90 => new(round, JoustPhase.Betting, 0, 1),
            < 100 => new(round, JoustPhase.Closing, 0, 2),
            < 102 => new(round, JoustPhase.QuarterFinal, 0, 2),
            < 104 => new(round, JoustPhase.SemiFinal, 1, 2),
            < 108 => new(round, JoustPhase.Final, 2, 3),
            < 110 => new(round, JoustPhase.ResultReview, 3, 3),
            _ => new(round, JoustPhase.Settled, 3, 4)
        };
    }

    public bool Racing => Phase is JoustPhase.QuarterFinal or JoustPhase.SemiFinal or JoustPhase.Final or JoustPhase.ResultReview;
}
