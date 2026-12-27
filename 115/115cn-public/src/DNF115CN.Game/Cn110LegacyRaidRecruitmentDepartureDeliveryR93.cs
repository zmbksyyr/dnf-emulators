#nullable enable
using System;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Retains the authored legacy-raid return-to-recruitment roster and waiting
/// state until one recipient confirms both packets in order.
/// </summary>
public sealed class Cn110LegacyRaidRecruitmentDepartureDeliveryR93
{
    private readonly byte[] roster;
    private readonly byte[] waiting;
    private int stage;

    public Cn110LegacyRaidRecruitmentDepartureDeliveryR93(
        GameConnectionState connection,
        byte[] roster,
        byte[] waiting)
    {
        Connection = connection ?? throw new ArgumentNullException(nameof(connection));
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(waiting);
        this.roster = (byte[])roster.Clone();
        this.waiting = (byte[])waiting.Clone();
    }

    public GameConnectionState Connection { get; }

    public bool Delivered => stage == 2;

    public async Task<bool> PublishAsync(
        Func<byte[], Task<bool>> publishRoster,
        Func<byte[], Task<bool>> publishWaiting)
    {
        ArgumentNullException.ThrowIfNull(publishRoster);
        ArgumentNullException.ThrowIfNull(publishWaiting);
        if (stage == 0)
        {
            if (!await publishRoster(roster))
            {
                return false;
            }
            stage = 1;
        }

        if (stage == 1)
        {
            if (!await publishWaiting(waiting))
            {
                return false;
            }
            stage = 2;
        }

        return true;
    }
}
