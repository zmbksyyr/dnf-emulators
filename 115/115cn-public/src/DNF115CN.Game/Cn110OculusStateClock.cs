using System;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static partial class Cn115OculusState
{
    // Native 1000190: the final field is clear time, not a live battle stopwatch.
    public static byte[] State(OculusRun run, DateTimeOffset now, bool resultPresented = false)
    {
        uint state = run.State switch
        {
            OculusRun.RunState.Ready => 0u,
            OculusRun.RunState.Countdown => 1u,
            OculusRun.RunState.Fighting or OculusRun.RunState.Suspended => 2u,
            OculusRun.RunState.Succeeded => 3u,
            OculusRun.RunState.Result => resultPresented ? 5u : 3u,
            _ => 5u
        };
        uint reason = run.State == OculusRun.RunState.Abandoned ? 2u : run.SucceededAt.HasValue ? 1u : 0u;
        DateTimeOffset prayerAt = run.State == OculusRun.RunState.Countdown && run.StartedAt is { } started
            ? started : now;
        uint clearMilliseconds = run.SucceededAt is { } succeeded && run.ReadyAt is { } ready
            ? (uint)Math.Clamp((succeeded - ready).TotalMilliseconds, 0, uint.MaxValue) : 0u;
        return OculusCn115.StateInfo(state, reason, run.Prayer(prayerAt),
            checked((byte)run.CoinLimit), checked((byte)run.CoinsUsed), clearMilliseconds);
    }
}
