#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Delivers a committed Mist crossing independently to each frozen party
/// member. DeliverMistCrossing already stores Left/Acknowledged/Finished after
/// each completed stage, so an interrupted target can resume without blocking
/// later online members.
/// </summary>
public sealed partial class Cn115RaidPreparation
{
    private async Task DeliverMistCrossingMembersR66(
        IEnumerable<RaidBattle.Participant> members,
        CancellationToken ct)
    {
        foreach (RaidBattle.Participant member in members)
        {
            try
            {
                await DeliverMistCrossing(member, ct);
            }
            catch (IOException ex)
            {
                log.Write(ProtocolLogLevel.Warn, "MIST",
                    "Committed crossing retained: " + ex.Message,
                    member.Connection.ConnectionId);
            }
            catch (OperationCanceledException ex)
                when (member.Connection.Disconnected.IsCancellationRequested)
            {
                log.Write(ProtocolLogLevel.Warn, "MIST",
                    "Committed crossing retained after member disconnect: " + ex.Message,
                    member.Connection.ConnectionId);
            }
        }
    }
}
