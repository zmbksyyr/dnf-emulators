#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Publishes a multi-packet modern-raid card result from its last confirmed
/// packet.  The caller-owned cursor remains valid while the final state packet
/// is retried, avoiding duplicate card packets after a partial delivery.
/// </summary>
internal static class Cn110ModernRaidCardDeliveryR75
{
    internal static async Task<bool> PublishAsync(
        IReadOnlyList<byte[]> cards,
        int cursor,
        Func<byte[], Task<bool>> send,
        Action<int> advance)
    {
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentNullException.ThrowIfNull(send);
        ArgumentNullException.ThrowIfNull(advance);
        if (cursor < 0 || cursor > cards.Count)
        {
            throw new InvalidOperationException("Modern raid card cursor is outside its authored packet set");
        }

        while (cursor < cards.Count)
        {
            if (!await send(cards[cursor]))
            {
                return false;
            }

            cursor++;
            advance(cursor);
        }

        return true;
    }
}
