#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Confirms a legacy raid ground-death projection only after its send
/// completes, allowing room-load retries to skip already confirmed actors.
/// </summary>
public static class Cn110LegacyRaidGroundDeathDeliveryR103
{
    public static async Task PublishAsync<T>(
        T key,
        ISet<T> delivered,
        Func<Task> publish)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(delivered);
        ArgumentNullException.ThrowIfNull(publish);

        if (delivered.Contains(key))
        {
            return;
        }

        await publish();
        delivered.Add(key);
    }
}
