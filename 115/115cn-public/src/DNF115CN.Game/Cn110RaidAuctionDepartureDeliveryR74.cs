#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Retains the two authored departure notifications until every currently
/// connected post-auction leaver has received them.  The raid directory must
/// not discard those members before their delivery cursors complete.
/// </summary>
public sealed partial class Cn115RaidPreparation
{
    private readonly Dictionary<(string Run, long Character, long Connection), byte>
        auctionDepartureDeliveryR74 = new();

    private async Task<bool> DeliverAuctionDeparturesR74(
        string runId,
        Cn115RaidDirectory.Snapshot snapshot,
        ModernRaidRun run,
        CancellationToken ct)
    {
        bool delivered = true;
        byte[] disband = PartyCn115.EncodeDisband(
            (ushort)(snapshot.Key & 0xFFFFu),
            snapshot.Server,
            snapshot.Channel);
        byte[] remove = RaidCommandCn115.Remove(snapshot.Key);

        foreach (Cn115RaidDirectory.Member member in snapshot.Members.Where(m =>
                     Current(m) && run.Members.Any(saved =>
                         saved.Character == m.Character && saved.ExitAfterAuction)))
        {
            (string, long, long) key =
                (runId, member.Character, member.Connection!.ConnectionId);
            byte stage = auctionDepartureDeliveryR74.GetValueOrDefault(key);
            if (stage < 1)
            {
                if (!await TrySend(member.Connection, 0, 9, disband, ct))
                {
                    delivered = false;
                    continue;
                }

                auctionDepartureDeliveryR74[key] = stage = 1;
            }

            if (stage < 2)
            {
                if (!await TrySend(member.Connection, 0, 578, remove, ct))
                {
                    delivered = false;
                    continue;
                }

                auctionDepartureDeliveryR74[key] = 2;
            }
        }

        return delivered;
    }

    private void CompleteAuctionDeparturesR74(string runId)
    {
        foreach ((string Run, long Character, long Connection) key in
                 auctionDepartureDeliveryR74.Keys.Where(k => k.Run == runId).ToArray())
        {
            auctionDepartureDeliveryR74.Remove(key);
        }
    }
}
