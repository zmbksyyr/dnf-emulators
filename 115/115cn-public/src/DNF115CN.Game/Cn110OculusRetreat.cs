using System;
using System.Linq;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class OculusRun
{
    // Native 1.1.0 RVA 39bea0: suspension is repeatable even after all lives are used.
    // Keep reconstruction connection/attempt fencing: only the current suspension or
    // its immediately preceding battle can repeat the operation.
    public bool Suspend(long actor, long connection, long attempt, DateTimeOffset now)
    {
        Advance(now);
        if (actor != Leader || !Online(actor) || members[actor].Connection != connection)
            return false;
        if (State == RunState.Suspended)
            return attempt == Attempt || (Attempt > 0 && attempt == Attempt - 1);
        if (State != RunState.Fighting || attempt != Attempt)
            return false;
        State = RunState.Suspended;
        Attempt++;
        return true;
    }

    // Native 1.1.0 RVA 39bf40 clones dead members and clears only Dead before
    // entering Fighting. Do not replenish coins, reset life generations, or roll
    // back encounter/drop/award state. Both C1737 and the retry route call here.
    public bool Resume(long actor, DateTimeOffset now)
    {
        Advance(now);
        if (State != RunState.Suspended || actor != Leader || !AllOnline())
            return false;
        foreach (Member member in members.Values.Where(m => m.Dead).ToArray())
            members[member.Character] = member with { Dead = false };
        State = RunState.Fighting;
        Attempt++;
        return true;
    }
}
