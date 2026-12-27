#nullable enable
using System;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Retains the three already-authored packets that finish a committed Nabel
/// single-raid departure.  Reconciliation resumes at the first packet that
/// was not confirmed instead of replaying the complete departure sequence.
/// </summary>
public sealed class Cn110NabelLeaveDeliveryR79
{
    public Cn110NabelLeaveDeliveryR79(byte[] body, uint raid)
    {
        Body = body ?? throw new ArgumentNullException(nameof(body));
        Raid = raid;
    }

    public byte[] Body { get; }

    public uint Raid { get; }

    private byte stage;

    public async Task<bool> PublishAsync(
        Func<Task<bool>> publishDisband,
        Func<Task<bool>> publishRemove,
        Func<Task<bool>> publishResponse)
    {
        ArgumentNullException.ThrowIfNull(publishDisband);
        ArgumentNullException.ThrowIfNull(publishRemove);
        ArgumentNullException.ThrowIfNull(publishResponse);

        if (stage < 1)
        {
            if (!await publishDisband())
            {
                return false;
            }

            stage = 1;
        }

        if (stage < 2)
        {
            if (!await publishRemove())
            {
                return false;
            }

            stage = 2;
        }

        if (stage < 3)
        {
            if (!await publishResponse())
            {
                return false;
            }

            stage = 3;
        }

        return true;
    }
}
