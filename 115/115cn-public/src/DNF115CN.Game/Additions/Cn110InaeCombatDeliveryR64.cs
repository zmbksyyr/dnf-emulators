#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Isolates client transport failures after an Inae combat mutation has already
/// been committed. The authoritative death/actor state remains in the run and
/// later reconciliation can replay it to the failed member.
/// </summary>
public sealed partial class Cn115RaidPreparation
{
    private async Task DeliverInaeCombatR64(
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
                log.Write(ProtocolLogLevel.Warn, "INAE",
                    $"Committed {context} retained: {ex.Message}",
                    member.Connection.ConnectionId);
            }
            catch (OperationCanceledException ex)
                when (member.Connection.Disconnected.IsCancellationRequested)
            {
                log.Write(ProtocolLogLevel.Warn, "INAE",
                    $"Committed {context} retained after disconnected member cancellation: {ex.Message}",
                    member.Connection.ConnectionId);
            }
        }
    }
}
