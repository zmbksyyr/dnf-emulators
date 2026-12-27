#nullable enable
using System;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Confirms a changed Mist raid byte snapshot only after its wire send succeeds.
/// </summary>
public static class Cn110MistStateSnapshotDeliveryR90
{
    public static async Task<bool> PublishChangedAsync(
        byte[] current,
        byte[] next,
        Func<byte[], Task<bool>> publish,
        Action<byte[]> confirm)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(publish);
        ArgumentNullException.ThrowIfNull(confirm);
        if (current.AsSpan().SequenceEqual(next))
        {
            return true;
        }

        if (!await publish(next))
        {
            return false;
        }

        confirm((byte[])next.Clone());
        return true;
    }
}
