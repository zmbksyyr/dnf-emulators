using System;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Game.Protocol;

// Native aaeee0/13eb9a0: this format is enabled only for contagion quests.
public static class Cn110MultiDungeonHunt
{
    public static bool Enabled(string path) => path.Replace('\\', '/').StartsWith(
        "contents/2025/worldbosscontagion/quest/", StringComparison.OrdinalIgnoreCase);

    public static bool ValidTargets(int[]? values)
    {
        if (values == null || values.Length <= 2 || values.Length % 2 != 0) return false;
        for (int i = 0; i < values.Length; i += 2)
            if (values[i] <= 0 || values[i + 1] < -1) return false;
        return true;
    }

    public static PvfQuestObjectives.ParseResult Parse(string type, int[] targets, int[] alternatives)
    {
        if (targets is not [-1, -1, > 0, > 0] || !ValidTargets(alternatives))
            return new(type, null, "Conflicting multi-dungeon hunt restrictions");
        var pairs = new PvfQuestObjectives.DungeonTarget[alternatives.Length / 2];
        for (int i = 0; i < pairs.Length; i++) pairs[i] = new(alternatives[2 * i], alternatives[2 * i + 1]);
        return new(type, new PvfQuestObjectives.Hunt(-1, -1, targets[2], targets[3]) { Alternatives = pairs }, null);
    }

    // Native 13efb10/13f4010: exact difficulty or -1; this is not a minimum difficulty.
    public static bool Matches(PvfQuestObjectives.Hunt rule, PvfQuestObjectives.Run run, int monster) =>
        rule.Monster == monster && (rule.Dungeon == -1 || rule.Dungeon == run.Dungeon) &&
        (rule.Difficulty == -1 || rule.Difficulty == run.Difficulty) &&
        (rule.Alternatives.Length == 0 || rule.Alternatives.Any(t =>
            t.Dungeon == run.Dungeon && (t.Difficulty == -1 || t.Difficulty == run.Difficulty)));

    public static bool Supported(PvfQuestObjectives.Hunt rule, IReadOnlySet<uint>? dungeons) =>
        rule.Alternatives.Length == 0 || (dungeons != null && rule.Alternatives.All(t =>
            t.Dungeon > 0 && dungeons.Contains(checked((uint)t.Dungeon))));
}
