#nullable enable
using System;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Publishes one changed Inae snapshot and confirms it only after the wire send
/// succeeds, allowing the caller to stop before dependent snapshots overtake it.
/// </summary>
public static class Cn110InaeStateSnapshotDeliveryR89
{
    public static async Task<bool> PublishChangedAsync(
        byte[]? current,
        byte[] next,
        Func<byte[], Task<bool>> publish,
        Action<byte[]> confirm)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(publish);
        ArgumentNullException.ThrowIfNull(confirm);
        if (current != null && current.AsSpan().SequenceEqual(next))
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
