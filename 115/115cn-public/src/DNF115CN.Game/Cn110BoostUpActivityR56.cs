#nullable enable
using System;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Registers event 662 as a default activity only when the current PVF's
/// calendar entry and the real BoostUp enrollment describe the same period.
/// </summary>
public static class Cn110BoostUpActivityR56
{
    public const ushort Event = 662;

    public static ushort[] Defaults(Cn115BoostUpTraining? training, PvfActivityCatalog? catalog)
    {
        PvfBoostUpTrainingEnrollmentCatalog? enrollment = training?.Enrollment;
        PvfActivityCatalog.Activity? activity = catalog?.Find(Event);
        if (enrollment is null || activity is null ||
            activity.PeriodStartsAt is not long starts ||
            activity.PeriodEndsAt is not long ends || ends <= starts ||
            starts != enrollment.Begins.ToUnixTimeSeconds() ||
            ends != enrollment.Ends.ToUnixTimeSeconds() ||
            activity.Window != Cn110ItemBulk.CalendarWindow(Event))
        {
            return Array.Empty<ushort>();
        }

        return new[] { Event };
    }
}
