using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// Sirocco raid guide/squad run state — DATA/FRAMEWORK ONLY (see
// SiroccoDungeons.cs: no start op is wired, so no code path creates
// this yet). Mirrors OculusRun/EvildomRun shape for the day the
// guide-mode start op is captured live.
// Guide rules (17173 + PVF .dgn): coin limit 4 per dungeon, phase 1
// 40 min + 5 min standby + phase 2 40 min, flip reward needs >= 2
// dungeon clears, entry consumes NO fatigue (.dgn [no fatigue] +
// [enter without fatigue] 1), weekly 2 / daily 1 (shared across the
// 4 raid modes).
public sealed class SiroccoRun
{
    public uint Id;
    public byte Phase;
    public bool InBreak;
    public bool Finished;
    public bool Failed;
    public DateTimeOffset PhaseStartedAt;
    public DateTimeOffset ExpiresAt;
    public DateTimeOffset BreakEndsAt;
    public readonly HashSet<uint> Cleared = new();
    public int CoinsUsed;

    public SiroccoRun(uint leaderCharId, DateTimeOffset now)
    {
        Id = 0xC90000u | (leaderCharId & 0xFFFFu);
        Phase = 1;
        PhaseStartedAt = now;
        ExpiresAt = now.AddSeconds(SiroccoDungeons.Phase1Seconds);
    }

    public void Tick(DateTimeOffset now)
    {
        if (Finished || Failed) return;
        if (InBreak && now >= BreakEndsAt)
        {
            InBreak = false;
            Phase = 2;
            PhaseStartedAt = now;
            ExpiresAt = now.AddSeconds(SiroccoDungeons.Phase2Seconds);
        }
        else if (!InBreak && now >= ExpiresAt) Failed = true;
    }

    public uint Remaining(DateTimeOffset now)
    {
        if (Finished || Failed) return 0;
        var end = InBreak ? BreakEndsAt : ExpiresAt;
        return (uint)Math.Clamp(Math.Ceiling((end - now).TotalSeconds), 0, 3000);
    }

    // Flip reward eligibility: >= 2 dungeon clears (guides).
    public bool FlipEligible => Cleared.Count >= 2;

    public bool CanEnter(uint id, DateTimeOffset now)
    {
        Tick(now);
        if (Finished || Failed || InBreak) return false;
        if (!SiroccoDungeons.IsRaidDungeon(id) || Cleared.Contains(id)) return false;
        if (Phase == 1 && !SiroccoDungeons.IsPhase1(id)) return false;
        if (Phase == 2 && !SiroccoDungeons.IsPhase2(id)) return false;
        return Remaining(now) > 0;
    }

    public bool MarkCleared(uint id, DateTimeOffset now)
    {
        if (!Cleared.Add(id)) return false;
        if (Phase == 1 && id == 100000246u) { InBreak = true; BreakEndsAt = now.AddSeconds(SiroccoDungeons.BreakSeconds); return true; }
        if (Phase == 2 && id == 100000275u) { Finished = true; return true; }
        return true;
    }
}
