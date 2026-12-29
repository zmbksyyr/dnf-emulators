using System.Linq;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

// [SERVER_POLICY] Solo only. The current script lists three party votes, two
// lock vectors and a final clear event, but no solo peer to supply another vote.
// Refuse other rule shapes instead of assuming that an empty lock means victory.
internal static class PvfMistSoloMu
{
    internal const int Room = PvfMistRaidAdventure.InitialMuDungeon;

    internal static bool Authored(PvfModernRaidCatalog.Phase phase, int party)
    {
        var locks = phase.MistMuHpLocks;
        if (phase.RaidId != 11 || party is < 1 or > 3 || locks == null ||
            locks.ForPhase(1).Count != 1 || locks.ForPhase(1)[0] <= 0 || locks.ForPhase(2).Count != 0)
            return false;
        bool Action(string trigger, string name) => phase.Rules.Any(r =>
            r.Trigger.Any(s => s.Name == trigger) && r.Behavior.Any(s => s.Name == name));
        return Action($"mu party{party} phase2", "check mu phase2") &&
            Action("asrahan raid clear", "set timer") && Action("check timer end", "clear phase");
    }

    internal static bool Second(ModernRaidPhase phase, int party)
    {
        return phase.Symbol("floor") == 3 && phase.Symbol("mu dungeon phase") == 2 &&
            phase.Symbol("mu hp lock") == 0 && phase.Symbol($"mu party{party} phase2") == 1 &&
            Authored(phase.Rules, party) && phase.Symbol("mu hp") >= 0 &&
            phase.Symbol("mu hp") <= phase.Rules.MistMuHpLocks!.ForPhase(1)[0] &&
            (long)phase.Symbol($"mu party{party} damage") + phase.Symbol("mu hp") == phase.Symbol("mu max hp");
    }
}
