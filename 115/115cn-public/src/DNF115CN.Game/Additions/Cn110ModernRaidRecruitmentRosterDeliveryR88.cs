#nullable enable
using System;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Retains the full recruitment roster authored after a modern raid closes
/// until its recipient confirms the packet.
/// </summary>
public sealed class Cn110ModernRaidRecruitmentRosterDeliveryR88
{
    private byte[] body = Array.Empty<byte>();
    private bool pending;

    public void Begin(byte[] next)
    {
        ArgumentNullException.ThrowIfNull(next);
        body = (byte[])next.Clone();
        pending = true;
    }

    public async Task<bool> PublishPendingAsync(Func<byte[], Task<bool>> publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        if (!pending)
        {
            return true;
        }

        if (!await publish(body))
        {
            return false;
        }

        pending = false;
        return true;
    }
}
