#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Retains the ordered member-life packets created by an authored Nabel room
/// load. A later board reconciliation finishes a partially delivered load
/// before publishing dependent board state.
/// </summary>
public sealed class Cn110NabelLifeDeliveryR85
{
    private byte[][] packets = Array.Empty<byte[]>();
    private int cursor;
    private bool pending;

    public void Begin(IReadOnlyList<byte[]> next)
    {
        ArgumentNullException.ThrowIfNull(next);
        packets = new byte[next.Count][];
        for (int i = 0; i < next.Count; i++)
        {
            packets[i] = (byte[])next[i].Clone();
        }

        cursor = 0;
        pending = true;
    }

    public async Task<bool> PublishPendingAsync(Func<byte[], Task<bool>> publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        if (!pending)
        {
            return true;
        }

        while (cursor < packets.Length)
        {
            if (!await publish(packets[cursor]))
            {
                return false;
            }

            cursor++;
        }

        pending = false;
        return true;
    }
}
