using System;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class LegionRun
{
    public sealed partial record ApocalypseProgress
    {
        public ushort ReentryGeneration { get; set; }
        public bool ReentryPending { get; set; }
        public uint FirstBossEnteredAt { get; set; }
        public uint PreviousFirstBossEnteredAt { get; set; }
    }

    // Native 11dd00: consume the pending reentry once, inside the run transaction.
    private void BeginApocalypseEntry(DateTimeOffset now)
    {
        if (apocalypse is null) return;
        apocalypse = apocalypse with
        {
            ReentryGeneration = apocalypse.ReentryPending
                ? checked((ushort)(apocalypse.ReentryGeneration + 1)) : apocalypse.ReentryGeneration,
            ReentryPending = false
        };
        if (Phase == 1) RecordApocalypseBossEntry(now);
    }

    // Native 11dda0: protocol uses checked uint Unix seconds, not milliseconds.
    private void RecordApocalypseBossEntry(DateTimeOffset now)
    {
        apocalypse = apocalypse! with
        {
            PreviousFirstBossEnteredAt = apocalypse.FirstBossEnteredAt,
            FirstBossEnteredAt = checked((uint)now.ToUnixTimeSeconds())
        };
    }
}
