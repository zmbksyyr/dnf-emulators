#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Retains ordered legacy-raid member life packets for one recipient until all
/// authored packets are confirmed.
/// </summary>
public sealed class Cn110LegacyRaidLifeDeliveryR94
{
    private readonly Queue<byte[]> pending = new();

    public void Enqueue(byte[] body)
    {
        ArgumentNullException.ThrowIfNull(body);
        pending.Enqueue((byte[])body.Clone());
    }

    public async Task<bool> PublishPendingAsync(Func<byte[], Task<bool>> publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        while (pending.Count > 0)
        {
            if (!await publish(pending.Peek()))
            {
                return false;
            }
            pending.Dequeue();
        }
        return true;
    }
}
