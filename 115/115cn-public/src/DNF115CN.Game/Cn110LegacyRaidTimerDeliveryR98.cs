#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Publishes changed legacy-raid timer values in authored order and stops at
/// the first value that was not confirmed by the recipient.
/// </summary>
public static class Cn110LegacyRaidTimerDeliveryR98
{
    public static async Task<bool> PublishAsync<TTimer>(
        IReadOnlyList<TTimer> next,
        IDictionary<(int PhaseIndex, int Dungeon), int> delivered,
        Func<TTimer, int> phase,
        Func<TTimer, int> dungeon,
        Func<TTimer, int> deadline,
        Func<TTimer, bool> expired,
        Func<TTimer, Task<bool>> publish)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(delivered);
        ArgumentNullException.ThrowIfNull(phase);
        ArgumentNullException.ThrowIfNull(dungeon);
        ArgumentNullException.ThrowIfNull(deadline);
        ArgumentNullException.ThrowIfNull(expired);
        ArgumentNullException.ThrowIfNull(publish);

        foreach (TTimer timer in next)
        {
            (int PhaseIndex, int Dungeon) key = (phase(timer), dungeon(timer));
            int due = deadline(timer);
            if (delivered.TryGetValue(key, out int current) && current == due)
            {
                continue;
            }

            if (!await publish(timer))
            {
                return false;
            }

            if (expired(timer))
            {
                delivered.Remove(key);
            }
            else
            {
                delivered[key] = due;
            }
        }

        return true;
    }
}
