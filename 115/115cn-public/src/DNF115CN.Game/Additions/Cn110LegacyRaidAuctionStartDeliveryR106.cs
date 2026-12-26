#nullable enable
using System;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Tracks the two authored packets that open each legacy raid-auction lot.
/// </summary>
public sealed class Cn110LegacyRaidAuctionStartDeliveryR106
{
    public sealed record Result(bool Complete, bool StateConfirmed);

    private int stateIndex = -1;
    private int startIndex = -1;

    public async Task<Result> PublishAsync(
        int index,
        Func<Task<bool>> publishState,
        Func<Task<bool>> publishStart)
    {
        ArgumentNullException.ThrowIfNull(publishState);
        ArgumentNullException.ThrowIfNull(publishStart);

        if (stateIndex != index)
        {
            if (!await publishState())
            {
                return new Result(false, false);
            }

            stateIndex = index;
        }

        if (startIndex != index)
        {
            if (!await publishStart())
            {
                return new Result(false, true);
            }

            startIndex = index;
        }

        return new Result(true, true);
    }
}
