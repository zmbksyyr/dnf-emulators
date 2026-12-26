#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Publishes changed Bakal dungeon availability snapshots in their authored
/// enumeration order and stops at the first unconfirmed packet.
/// </summary>
public static class Cn110BakalAvailabilityDeliveryR91
{
    public static async Task<bool> PublishAsync(
        IReadOnlyList<KeyValuePair<int, bool>> next,
        IDictionary<int, bool> delivered,
        Func<int, bool, Task<bool>> publish)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(delivered);
        ArgumentNullException.ThrowIfNull(publish);
        foreach (KeyValuePair<int, bool> dungeon in next)
        {
            if (delivered.TryGetValue(dungeon.Key, out bool current) && current == dungeon.Value)
            {
                continue;
            }

            if (!await publish(dungeon.Key, dungeon.Value))
            {
                return false;
            }

            delivered[dungeon.Key] = dungeon.Value;
        }

        return true;
    }
}
