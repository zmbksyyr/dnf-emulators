#nullable enable
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Attempts the authored Nabel combat-party roster for every owned member.
/// One unavailable recipient must not prevent later online members from
/// receiving the roster during the same reconciliation pass.
/// </summary>
public sealed partial class Cn115RaidPreparation
{
    private async Task<bool> DeliverNabelPartyRosterR71(
        Cn115RaidDirectory.Member[] group,
        byte[] body,
        CancellationToken ct,
        uint raidKey = 0)
    {
        bool delivered = true;
        foreach (Cn115RaidDirectory.Member member in group)
        {
            GameConnectionState? mc = member.Connection;
            if (mc == null || !Current(member) || mc.StreamBroken || mc.Disconnected.IsCancellationRequested ||
                !await SendRaidPartyNetworkPreludeAsync(group, member, raidKey, "NABEL", ct) ||
                !await TrySend(mc, 0, 9, body, ct))
            {
                delivered = false;
            }
        }

        return delivered;
    }
}
