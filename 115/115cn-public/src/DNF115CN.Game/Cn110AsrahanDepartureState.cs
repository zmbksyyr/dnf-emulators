using System;
using System.Linq;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class AsrahanPreRun
{
    public sealed partial record Member
    {
        // Native Member.PrintMembers 50d20: independent of timeout expiry.
        public bool VoluntaryDeparture { get; set; }
    }

    // Native 4bf90. This changes membership only; claims remain in Exit/Claim.
    public bool Depart(long actor, long connection, DateTimeOffset now)
    {
        if (Closed || !members.TryGetValue(actor, out var member) || member.Expired || exited.Contains(actor))
            return false;
        if (member.Connection != 0 && member.Connection != connection) return false;
        if (State == RunState.Succeeded) return Exit(actor);

        members[actor] = member with
        {
            Connection = 0, DisconnectedAt = now, Expired = true,
            VoluntaryDeparture = true, Loaded = false
        };
        // 4a4a0 confirms +110 is AdmittedAt.HasValue, not Published.
        if (!AdmittedAt.HasValue || members.Values.All(m => m.Expired))
        {
            State = RunState.Abandoned;
            SuspendedState = null;
            ClearLoads();
            return true;
        }
        if (Leader == actor) Leader = Members.First(m => !m.Expired).Character;
        if (State == RunState.Fighting)
        {
            Attempt++;
            ClearLoads();
        }
        if (State == RunState.Suspended) Resume(Leader, now);
        AdvanceVote(now);
        return true;
    }
}
