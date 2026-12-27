#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Confirms the navigation-retreat acknowledgement only after its send
/// completes so a later town-return retry does not repeat the first stage.
/// </summary>
public static class Cn110LegacyRaidNavigationAckDeliveryR105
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
