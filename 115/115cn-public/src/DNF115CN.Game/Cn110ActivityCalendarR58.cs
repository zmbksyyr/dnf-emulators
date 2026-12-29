#nullable enable
using System;

namespace DNF115CN.Game.Protocol;

internal readonly record struct Cn110ActivityDefaultWindowR58(
    bool Authored,
    bool Active,
    long StartsAt,
    long EndsAt);

/// <summary>
/// Applies a PVF-authored calendar to default-enabled activities.  Defaults
/// without an authored period retain the legacy always-enabled behavior; a
/// partial or malformed authored period is rejected instead of being exposed
/// forever by local configuration.
/// </summary>
internal static class Cn110ActivityCalendarR58
{
    internal static Cn110ActivityDefaultWindowR58 Resolve(
        PvfActivityCatalog.Activity? activity,
        long now)
    {
        if (activity?.PeriodStartsAt is null && activity?.PeriodEndsAt is null)
            return new(false, true, long.MinValue, long.MaxValue);

        long? startsValue = activity?.PeriodStartsAt;
        long? endsValue = activity?.PeriodEndsAt;
        if (!startsValue.HasValue || !endsValue.HasValue ||
            startsValue.Value <= 0 || startsValue.Value > uint.MaxValue ||
            endsValue.Value <= 0 || endsValue.Value > uint.MaxValue ||
            endsValue.Value <= startsValue.Value)
            return new(true, false, 0, 0);

        long starts = startsValue.Value;
        long ends = endsValue.Value;
        return new(true, starts <= now && now < ends, starts, ends);
    }
}
