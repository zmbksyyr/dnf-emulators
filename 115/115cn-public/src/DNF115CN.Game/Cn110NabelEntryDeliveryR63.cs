#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Keeps an already persisted Artificial God room available when one member
/// disconnects during client entry delivery. Each target is independent; the
/// existing EntrySent/reconciliation state remains authoritative for retries.
/// </summary>
public sealed partial class Cn115RaidPreparation
{
    private async Task DeliverNabelEntriesR63(
        IEnumerable<RaidBattle.Participant> members,
        Func<RaidBattle.Participant, Task> deliver,
        string context)
    {
        foreach (RaidBattle.Participant member in members)
        {
            try
            {
                await deliver(member);
            }
            catch (IOException ex)
            {
                log.Write(ProtocolLogLevel.Warn, "NABEL",
                    $"Committed {context} retained: {ex.Message}",
                    member.Connection.ConnectionId);
            }
            catch (OperationCanceledException ex)
                when (member.Connection.Disconnected.IsCancellationRequested)
            {
                log.Write(ProtocolLogLevel.Warn, "NABEL",
                    $"Committed {context} retained after disconnected member cancellation: {ex.Message}",
                    member.Connection.ConnectionId);
            }
        }
    }
}
