#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Delivers an already committed Bakal crossing/finale room independently to
/// each party member. Failed targets retain EntrySent=false for RetryRooms.
/// </summary>
public sealed partial class Cn115RaidPreparation
{
    private async Task DeliverBakalEntriesR68(
        IEnumerable<RaidBattle.Participant> members,
        CancellationToken ct,
        string context)
    {
        foreach (RaidBattle.Participant member in members)
        {
            try
            {
                await adventure!.EnterRaidAsync(member, ct);
            }
            catch (IOException ex)
            {
                log.Write(ProtocolLogLevel.Warn, "RAID",
                    $"Committed {context} retained: {ex.Message}",
                    member.Connection.ConnectionId);
            }
            catch (OperationCanceledException ex)
                when (member.Connection.Disconnected.IsCancellationRequested)
            {
                log.Write(ProtocolLogLevel.Warn, "RAID",
                    $"Committed {context} retained after member disconnect: {ex.Message}",
                    member.Connection.ConnectionId);
            }
        }
    }
}
