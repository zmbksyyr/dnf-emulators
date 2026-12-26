#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Isolates target transport failures after a Bakal patrol actor has already
/// been committed. Other online room members must still receive the same actor
/// snapshot and reconciliation must continue.
/// </summary>
public sealed partial class Cn115RaidPreparation
{
    private async Task DeliverBakalCombatR69(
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
