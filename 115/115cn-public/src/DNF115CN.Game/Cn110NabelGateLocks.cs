using System;
using System.Collections.Generic;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class ModernRaidPhase
{
    // Normal and hard: level-one EL and AN each remove one lock from level-two NA.
    // Record the kills even when NA has not advanced to its second form yet.
    private byte nabelGateKills;
    private bool TracksNabelGates => NabelScript.Mode is "normal" or "hard";

    private static byte GateBit(string id) => id switch { "EL" => 1, "AN" => 2, _ => 0 };

    private void RememberGate(NabelObject target)
    {
        if (TracksNabelGates && target.Level == 1)
            nabelGateKills |= GateBit(target.Id);
    }

    private int RemainingLocks(int initial)
    {
        int unlocked = (nabelGateKills & 1) + ((nabelGateKills >> 1) & 1);
        return Math.Max(-1, initial - unlocked);
    }

    private void RestoreGateKills(NabelState saved)
    {
        if (saved.GateKills > 3) throw new System.IO.InvalidDataException("Invalid Nabel gate progress");
        nabelGateKills = saved.GateKills;
        if (!TracksNabelGates) return;
        foreach (var target in nabelObjects.Values)
            if (target.Dead) RememberGate(target);
        if (nabelObjects.TryGetValue("NA", out var boss) && boss.Level == 2 && boss.HpLock >= 0)
            nabelObjects["NA"] = boss with { HpLock = Math.Min(boss.HpLock, RemainingLocks(1)) };
    }
}
