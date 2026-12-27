using System;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class OculusRun
{
    // Native 39cd60 uses floating seconds before rounding the percentage.
    // Truncating Remaining() first made each percentage point appear early.
    public byte Prayer(DateTimeOffset now)
    {
        if (Deadline is not { } deadline) return 0;
        double remaining = Math.Max(0, (deadline - (SucceededAt ?? now)).TotalSeconds);
        double percentage = (Mode.Seconds - remaining) * 100 / Mode.Seconds;
        return checked((byte)Math.Clamp(checked((int)Math.Floor(percentage)), 0, 100));
    }
}
