#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Retains the cursor of the current authored Bakal portrait-change packet
/// sequence. A changed sequence resets the cursor; an unchanged sequence
/// resumes after its last confirmed packet.
/// </summary>
public sealed class Cn110BakalPortraitDeliveryR82
{
    private byte[][] packets = Array.Empty<byte[]>();
    private int cursor;

    public async Task<bool> PublishAsync(
        IReadOnlyList<byte[]> next,
        Func<byte[], Task<bool>> publish)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(publish);

        if (!SameSequence(next))
        {
            packets = new byte[next.Count][];
            for (int i = 0; i < next.Count; i++)
            {
                packets[i] = (byte[])next[i].Clone();
            }

            cursor = 0;
        }

        while (cursor < packets.Length)
        {
            if (!await publish(packets[cursor]))
            {
                return false;
            }

            cursor++;
        }

        return true;
    }

    private bool SameSequence(IReadOnlyList<byte[]> next)
    {
        if (packets.Length != next.Count)
        {
            return false;
        }

        for (int i = 0; i < packets.Length; i++)
        {
            if (!packets[i].AsSpan().SequenceEqual(next[i]))
            {
                return false;
            }
        }

        return true;
    }
}
