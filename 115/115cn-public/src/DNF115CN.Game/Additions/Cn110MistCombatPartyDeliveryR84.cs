#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Retains the per-recipient cursor for the authored Mist combat-party
/// identity frames followed by its roster packet.
/// </summary>
public sealed class Cn110MistCombatPartyDeliveryR84
{
    private byte[][] identities = Array.Empty<byte[]>();
    private byte[] roster = Array.Empty<byte>();
    private int identityCursor;
    private bool rosterDelivered;

    public bool HasDelivered => rosterDelivered;

    public async Task<bool> PublishAsync(
        IReadOnlyList<byte[]> nextIdentities,
        byte[] nextRoster,
        Func<byte[], Task> publishIdentity,
        Func<byte[], Task<bool>> publishRoster)
    {
        ArgumentNullException.ThrowIfNull(nextIdentities);
        ArgumentNullException.ThrowIfNull(nextRoster);
        ArgumentNullException.ThrowIfNull(publishIdentity);
        ArgumentNullException.ThrowIfNull(publishRoster);

        if (!Same(nextIdentities, nextRoster))
        {
            identities = new byte[nextIdentities.Count][];
            for (int i = 0; i < nextIdentities.Count; i++)
            {
                identities[i] = (byte[])nextIdentities[i].Clone();
            }

            roster = (byte[])nextRoster.Clone();
            identityCursor = 0;
            rosterDelivered = false;
        }

        while (identityCursor < identities.Length)
        {
            await publishIdentity(identities[identityCursor]);
            identityCursor++;
        }

        if (!rosterDelivered)
        {
            if (!await publishRoster(roster))
            {
                return false;
            }

            rosterDelivered = true;
        }

        return true;
    }

    private bool Same(IReadOnlyList<byte[]> nextIdentities, byte[] nextRoster)
    {
        if (!roster.AsSpan().SequenceEqual(nextRoster) || identities.Length != nextIdentities.Count)
        {
            return false;
        }

        for (int i = 0; i < identities.Length; i++)
        {
            if (!identities[i].AsSpan().SequenceEqual(nextIdentities[i]))
            {
                return false;
            }
        }

        return true;
    }
}
