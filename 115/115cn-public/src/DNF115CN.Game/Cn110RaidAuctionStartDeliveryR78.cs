#nullable enable
using System;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Tracks the two authored packets that open each raid-auction lot.  A failure
/// of the lot payload must not force the already-confirmed stage packet to be
/// sent again on every reconciliation pass.
/// </summary>
public sealed class Cn110RaidAuctionStartDeliveryR78
{
    private int stateIndex = -1;
    private int startIndex = -1;

    public async Task<bool> PublishAsync(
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
                return false;
            }

            stateIndex = index;
        }

        if (startIndex != index)
        {
            if (!await publishStart())
            {
                return false;
            }

            startIndex = index;
        }

        return true;
    }
}
