#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Keeps a committed Inae map vote pending until its room transition reaches
/// the target member. A transport failure is not a successful vote delivery.
/// </summary>
public sealed partial class Cn115RaidPreparation
{
    private async Task<bool> TryDeliverInaeVoteRoomR65(
        RaidBattle.Participant member,
        CancellationToken ct)
    {
        try
        {
            await adventure!.SendRaidRoomAsync(member, retry: true, ct);
            return true;
        }
        catch (IOException ex)
        {
            log.Write(ProtocolLogLevel.Warn, "INAE",
                "Committed map-vote room retained: " + ex.Message,
                member.Connection.ConnectionId);
            return false;
        }
        catch (OperationCanceledException ex)
            when (member.Connection.Disconnected.IsCancellationRequested)
        {
            log.Write(ProtocolLogLevel.Warn, "INAE",
                "Committed map-vote room retained after member disconnect: " + ex.Message,
                member.Connection.ConnectionId);
            return false;
        }
    }
}
