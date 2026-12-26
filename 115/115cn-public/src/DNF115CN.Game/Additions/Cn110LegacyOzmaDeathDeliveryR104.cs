#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Preserves per-recipient ordering for Ozma independent-room death state.
/// A failed recipient is blocked for the rest of the current publication pass.
/// </summary>
public static class Cn110LegacyOzmaDeathDeliveryR104
{
    public static async Task<bool> PublishAsync<T>(
        T key,
        ISet<T> delivered,
        long recipient,
        ISet<long> blocked,
        Func<Task<bool>> publish)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(delivered);
        ArgumentNullException.ThrowIfNull(blocked);
        ArgumentNullException.ThrowIfNull(publish);

        if (delivered.Contains(key))
        {
            return true;
        }

        if (blocked.Contains(recipient) || !await publish())
        {
            blocked.Add(recipient);
            return false;
        }

        delivered.Add(key);
        return true;
    }
}
