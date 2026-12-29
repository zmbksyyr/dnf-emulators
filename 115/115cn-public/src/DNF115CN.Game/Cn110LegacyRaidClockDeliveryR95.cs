#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Publishes changed legacy-raid clock snapshots in authored order and stops at
/// the first unconfirmed clock.
/// </summary>
public static class Cn110LegacyRaidClockDeliveryR95
{
    public static async Task<bool> PublishAsync(
        IReadOnlyList<KeyValuePair<byte, DateTimeOffset?>> next,
        IDictionary<byte, DateTimeOffset?> delivered,
        Func<byte, DateTimeOffset?, Task<bool>> publish)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(delivered);
        ArgumentNullException.ThrowIfNull(publish);
        foreach (KeyValuePair<byte, DateTimeOffset?> clock in next)
        {
            if (delivered.TryGetValue(clock.Key, out DateTimeOffset? current) && current == clock.Value)
            {
                continue;
            }

            if (!await publish(clock.Key, clock.Value))
            {
                return false;
            }

            delivered[clock.Key] = clock.Value;
        }

        return true;
    }
}
