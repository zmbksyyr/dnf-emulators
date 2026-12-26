using System;
using System.Collections.Generic;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class PvfQuestChain
{
    // Recruitment is available before the complete encounter. Keep these guides in the
    // quest book so the character can accept before channel entry. Only the ordinary
    // server settlement path can advance their strictly matched dungeon objective.
    private static readonly Dictionary<long, (string Path, int Dungeon)> ConquestGuides = new()
    {
        [22899] = ("contents/2025/azuremain_scenario/quest/side/side_azuremain.qst", 100004131),
        [23110] = ("contents/2026/grandconstellationturtlelibrary/quest/guide/side_library.qst", 100005013),
        [23111] = ("contents/2026/castleoftheapostate/quest/guide/side_apostate.qst", 100003630)
    };

    private static uint? GuideThreshold(PvfContentRecord record, PvfQuestObjectives.ClearDungeon objective)
    {
        if (!ConquestGuides.TryGetValue(record.Id, out var guide) ||
            !record.Path.Replace('\\', '/').Equals(guide.Path, StringComparison.OrdinalIgnoreCase) ||
            objective.Count != 1 || objective.Alternatives is not [var target] ||
            target.Dungeon != guide.Dungeon || target.Difficulty != -1) return null;
        var sections = record.Sections;
        if (!SingleString(sections, "[type]", out string type) || type != "[clear dungeon index]" ||
            !sections.TryGetProperty("[fame value]", out var rows) ||
            rows.ValueKind != System.Text.Json.JsonValueKind.Array || rows.GetArrayLength() != 1 ||
            rows[0].ValueKind != System.Text.Json.JsonValueKind.Array || rows[0].GetArrayLength() != 1 ||
            rows[0][0].ValueKind != System.Text.Json.JsonValueKind.Number ||
            !rows[0][0].TryGetUInt32(out uint fame) || fame == 0) return null;
        return fame;
    }
}
