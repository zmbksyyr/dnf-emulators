#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Keeps a committed shared raid-room move deliverable when one target drops
/// during its room packet.  A disconnected target must not prevent later
/// online members from receiving the same authoritative room transition.
/// </summary>
public sealed partial class Cn115QuestAdventure
{
    private async Task DeliverCommittedRaidRoomMoveR70(
        IEnumerable<RaidBattle.Participant> members,
        CancellationToken ct)
    {
        foreach (RaidBattle.Participant member in members)
        {
            try
            {
                await SendRaidRoomAsync(member, retry: false, ct);
            }
            catch (IOException ex)
            {
                _log.Write(ProtocolLogLevel.Warn, "RAID",
                    "Committed room retained: " + ex.Message,
                    member.Connection.ConnectionId);
            }
            catch (OperationCanceledException ex)
                when (member.Connection.Disconnected.IsCancellationRequested)
            {
                _log.Write(ProtocolLogLevel.Warn, "RAID",
                    "Committed room retained after member disconnect: " + ex.Message,
                    member.Connection.ConnectionId);
            }
        }
    }
}
