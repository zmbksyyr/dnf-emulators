using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115AsrahanPrePreparation
{
    private async Task<bool> LeaveGeneralParty(GameConnectionState c, Cn115PartyDirectory.Snapshot party,
        ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (party.RunId == null) return false;
        var owner = Owner(c);
        var now = Clock.GetUtcNow();
        var run = runs.Find(owner, party.RunId, now)
            ?? throw new InvalidDataException("Missing Asrahan departure run");
        var phase = run.SuspendedState ?? run.State;
        // Native C13 gate; having a run does not permit arbitrary battle departure.
        if (phase is not (AsrahanPreRun.RunState.Ready or AsrahanPreRun.RunState.Countdown or AsrahanPreRun.RunState.Retreated))
            return true;
        var member = run.Members.Single(m => m.Account == owner.Account && m.Character == owner.Character);
        if (!Live(c, member) || (member.Connection != 0 && member.Connection != c.ConnectionId))
            throw new InvalidDataException("Asrahan departure connection changed");
        if (!run.Closed && !member.Expired && !run.Exited.Contains(owner.Character))
        {
            if (!Commit(owner, party.RunId, "leave:" + owner.Character, now, next =>
                {
                    if (!next.Depart(owner.Character, c.ConnectionId, now))
                        throw new InvalidDataException("Asrahan departure changed");
                }))
                throw new InvalidDataException("Asrahan departure commit failed");
            run = runs.Find(owner, party.RunId, now)
                ?? throw new InvalidDataException("Missing committed Asrahan departure");
        }
        // Execute releases expired owners atomically with the checkpoint, retaining
        // the original frozen entry roster and unpublished-refund accounting.
        await FinishPartyDeparture(c, party, run, frame, result: false, ct);
        return true;
    }
}
