#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Publishes changed Prey raid party orders in party order and stops at the
/// first value that was not confirmed by the recipient.
/// </summary>
public static class Cn110LegacyPreyOrderDeliveryR99
{
    public static async Task<bool> PublishAsync(
        int partyCount,
        Func<int, int> currentArea,
        IDictionary<int, int> delivered,
        Func<int, int, Task<bool>> publish)
    {
        ArgumentNullException.ThrowIfNull(currentArea);
        ArgumentNullException.ThrowIfNull(delivered);
        ArgumentNullException.ThrowIfNull(publish);

        for (int party = 0; party < partyCount; party++)
        {
            int area = currentArea(party);
            if (delivered.TryGetValue(party, out int previous) && previous == area)
            {
                continue;
            }

            if (!await publish(party, area))
            {
                return false;
            }

            delivered[party] = area;
        }

        return true;
    }
}
