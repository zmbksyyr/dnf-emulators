using System;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed partial class Cn115PartyCreateHandler
{
    private void RetainOrdinaryRosterRetry(
        Cn115PartyDirectory.Snapshot party,
        Exception failure)
    {
        ArgumentNullException.ThrowIfNull(party);
        ArgumentNullException.ThrowIfNull(failure);

        // Special-mode owners have their own reconciliation state machines.
        // Ordinary parties use the existing current-roster retry table, whose
        // replay resolves a fresh snapshot rather than trusting this capture.
        if (party.Options.Mode != 0)
        {
            return;
        }

        ordinaryRosterRetries[party.Id] = party;
        log.Write(
            ProtocolLogLevel.Warn,
            "PARTY",
            $"Ordinary roster {party.Id} retained after recipient failure: {failure.Message}");
    }
}
