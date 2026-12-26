#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Confirms an existing legacy-raid dungeon potion view only after its packet
/// is accepted, allowing later room and world state to be gated.
/// </summary>
public static class Cn110LegacyRaidPotionDeliveryR96
{
    public static async Task<bool> PublishAsync<T>(
        T key,
        ISet<T> delivered,
        Func<Task<bool>> publish)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(delivered);
        ArgumentNullException.ThrowIfNull(publish);
        if (delivered.Contains(key))
        {
            return true;
        }

        if (!await publish())
        {
            return false;
        }

        delivered.Add(key);
        return true;
    }
}
