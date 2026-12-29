#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Delivers an already committed Mist room entry independently to every member.
/// A disconnected target must not prevent later online members from receiving
/// the same persisted room. Failed members remain EntrySent=false and are
/// therefore eligible for the existing replay/reconcile paths.
/// </summary>
public sealed partial class Cn115RaidPreparation
{
    private async Task DeliverMistEntriesR62(
        IEnumerable<RaidBattle.Participant> members,
        CancellationToken ct)
    {
        foreach (RaidBattle.Participant member in members)
        {
            try
            {
                await adventure!.EnterMistRaidAsync(member, ct);
            }
            catch (IOException ex)
            {
                log.Write(ProtocolLogLevel.Warn, "MIST",
                    "Committed room retained after member entry interruption: " + ex.Message,
                    member.Connection.ConnectionId);
            }
            catch (OperationCanceledException ex)
                when (member.Connection.Disconnected.IsCancellationRequested)
            {
                log.Write(ProtocolLogLevel.Warn, "MIST",
                    "Committed room retained after disconnected member entry cancellation: " + ex.Message,
                    member.Connection.ConnectionId);
            }
        }
    }
}
