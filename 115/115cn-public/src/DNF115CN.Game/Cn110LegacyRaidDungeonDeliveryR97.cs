#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Publishes changed legacy-raid dungeon states in authored order and stops at
/// the first state that was not confirmed by the recipient.
/// </summary>
public static class Cn110LegacyRaidDungeonDeliveryR97
{
    public static async Task<bool> PublishAsync(
        int phase,
        IReadOnlyList<KeyValuePair<int, byte>> next,
        IDictionary<(int PhaseIndex, int Dungeon), byte> delivered,
        Func<int, byte, Task<bool>> publish)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(delivered);
        ArgumentNullException.ThrowIfNull(publish);

        foreach (KeyValuePair<int, byte> dungeon in next)
        {
            (int PhaseIndex, int Dungeon) key = (phase, dungeon.Key);
            if (delivered.TryGetValue(key, out byte current) && current == dungeon.Value)
            {
                continue;
            }

            if (!await publish(dungeon.Key, dungeon.Value))
            {
                return false;
            }

            delivered[key] = dungeon.Value;
        }

        return true;
    }
}
