#nullable enable
using System;
using System.Linq;
using DNF115CN.Game.Protocol;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.SpecialDungeons;

/// <summary>
/// Owned Lopes ejection-gauge transition.  The wire action is intentionally
/// left unbound until its opcode is captured; callers must commit this through
/// <see cref="ModernRaidRunStore.Execute"/> so the phase checkpoint and request
/// receipt are stored together.
/// </summary>
public sealed partial class ModernRaidRun
{
    public bool ReportMistLopesEjectionGauge(
        long actor,
        int dungeon,
        BakalBattleCn115.SymbolChange change,
        DateTimeOffset now)
    {
        if (RaidId != 11 || State != RunState.Fighting || !CanAct(actor, now) ||
            phase.Symbol("floor") != 2 || change.Operation != 0 || change.Value < 0 ||
            !members.TryGetValue(actor, out Member? member) || member is null || member.Party is < 1 or > 3 ||
            !battleMembers.TryGetValue(dungeon, out long[]? roster) || roster is null || !roster.Contains(actor) ||
            !mistStaticBattles.TryGetValue(dungeon, out MistStaticBattle? battle) || battle is null ||
            battle.Type != "lopes" || battle.Defeated ||
            !rules.Symbols.Names.TryGetValue(change.Id, out string? name) || name is null ||
            name != "lopes neutralize gauge")
        {
            return false;
        }

        int before = phase.Symbol(name);
        int maximum = phase.Symbol("max neutralize gauge");
        if (maximum <= 0 || change.Value <= before || change.Value > maximum)
        {
            return false;
        }

        if (!phase.ApplySymbol(name, change.Value))
        {
            return false;
        }

        SynchronizePhase(now);
        return true;
    }
}
