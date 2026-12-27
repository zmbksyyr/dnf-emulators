#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Retains independently confirmed Inae dungeon-clear projections.  The
/// participant projection may already be current while its following clear
/// packet is still pending.
/// </summary>
public sealed class Cn110InaeProgressDeliveryR81
{
    private readonly Dictionary<int, byte[]> clears = new();

    public void Reset(int dungeon)
    {
        clears.Remove(dungeon);
    }

    public async Task<bool> PublishClearAsync(
        int dungeon,
        byte[] body,
        Func<byte[], Task<bool>> publish)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(publish);

        if (clears.TryGetValue(dungeon, out byte[]? delivered) &&
            delivered.AsSpan().SequenceEqual(body))
        {
            return true;
        }

        if (!await publish(body))
        {
            return false;
        }

        clears[dungeon] = (byte[])body.Clone();
        return true;
    }
}
