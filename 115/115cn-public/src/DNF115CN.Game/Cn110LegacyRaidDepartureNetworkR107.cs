#nullable enable
using System;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Retains the two network notifications that precede a committed legacy raid
/// result departure.
/// </summary>
public static class Cn110LegacyRaidDepartureNetworkR107
{
    public sealed record Result(bool Complete, byte Stage);

    public static async Task<Result> PublishAsync(
        byte stage,
        Func<Task<bool>> publishDisband,
        Func<Task<bool>> publishRemove)
    {
        ArgumentNullException.ThrowIfNull(publishDisband);
        ArgumentNullException.ThrowIfNull(publishRemove);

        if (stage < 1)
        {
            if (!await publishDisband())
            {
                return new Result(false, stage);
            }

            stage = 1;
        }

        if (stage < 2)
        {
            if (!await publishRemove())
            {
                return new Result(false, stage);
            }

            stage = 2;
        }

        return new Result(true, stage);
    }
}
