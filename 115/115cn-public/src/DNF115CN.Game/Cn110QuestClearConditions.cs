using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

internal sealed partial class PvfAdventureBuilder
{
    private static bool TryQuestClearRule(Dictionary<string, List<object[]>> fields, out QuestRule? rule)
    {
        rule = null;
        // This is a recognizer over every quest. Multi-section quests belong to other rules.
        if (SingleQuestSection("[type]") is not ["[clear a dungeon]"] ||
            SingleQuestSection("[sub type]") is not [6] ||
            SingleQuestSection("[int data]") is not [int dungeon, int difficulty] || dungeon <= 0 || difficulty < -1 ||
            SingleQuestSection("[dungeon info]") is not [int infoDungeon, int infoDifficulty] ||
            infoDungeon != dungeon || infoDifficulty != difficulty ||
            SingleQuestSection("[level]") is not [int minimum, int _]) return false;
        rule = new(dungeon, 0, minimum, 0, difficulty, ClearCondition: true);
        return true;

        object[]? SingleQuestSection(string tag) =>
            fields.TryGetValue(tag, out var rows) && rows.Count == 1 ? rows[0] : null;
    }

    private sealed record QuestClearCell(int X, int Y, List<int> Maps);
    private sealed record QuestClearCondition(int Map, int[] Alternatives, (int, int) Boss, (int, int, int, int)[] Warps);

    // Native 11fcb90/11fd020. Keep the first base map at a coordinate; append authored layers.
    private QuestClearCondition ReadQuestClearCondition(PvfToken[] block)
    {
        var fields = Sections(block);
        var clear = One(fields, "[clear map]");
        if (clear.Length < 4 || clear[0] is not string kind || kind != "list" || clear[1] is not int count || count < 1 ||
            (long)clear.Length != (long)count + 3 || clear[^1] is not int terminal || terminal != 1 ||
            clear.Skip(2).Take(count).Any(v => v is not int map || map <= 0))
            throw Bad("Unsupported dungeon clear condition");
        int[] maps = clear.Skip(2).Take(count).Cast<int>().Distinct().ToArray();
        var cells = ReadQuestClearCells(fields);
        var candidates = maps.Select(map => cells.FirstOrDefault(c => c.Maps.Contains(map)) ??
                throw Bad("Clear-condition map is not in the maze"))
            .Distinct().OrderBy(c => c.X).ThenBy(c => c.Y).ToArray();
        var boss = One(fields, "[boss map]");
        var selected = boss is [int x, int y] ? candidates.FirstOrDefault(c => c.X == x && c.Y == y) : null;
        selected ??= candidates[0];
        int target = selected.Maps.First(maps.Contains);
        return new(target, maps.Where(m => m != target).ToArray(), (selected.X, selected.Y), ReadQuestClearWarps(cells));
    }

    private static QuestClearCell[] ReadQuestClearCells(Dictionary<string, List<object[]>> fields)
    {
        var cells = new List<QuestClearCell>();
        if (!fields.TryGetValue("[map specification]", out var rows)) throw Bad("Missing clear-condition map specification");
        foreach (object[] row in rows)
        {
            for (int i = 0; i < row.Length;)
            {
                if (row[i++] is not string kind) throw Bad("Invalid map kind");
                var values = new List<int>();
                while (i < row.Length && row[i] is int n) { values.Add(n); i++; }
                if (values.Count < 3 || kind is not ("map" or "boss" or "layered")) throw Bad("Unsupported map specification");
                var cell = cells.FirstOrDefault(c => c.X == values[0] && c.Y == values[1]);
                if (kind == "layered")
                {
                    if (cell == null) throw Bad("Layer without a base cell");
                    cell.Maps.AddRange(values.Skip(2));
                }
                else if (cell == null) cells.Add(new(values[0], values[1], new() { values[2] }));
            }
        }
        return cells.ToArray();
    }

    // Native 11fd640: only cinematic-end CHECKUP OBJECT behaviors with forced, state-independent MOVE MAP.
    private (int, int, int, int)[] ReadQuestClearWarps(QuestClearCell[] cells)
    {
        var result = new HashSet<(int, int, int, int)>();
        foreach (var source in cells)
        foreach (int map in source.Maps)
        {
            var action = Story(map).Action;
            var behaviors = Nested(action, "[BEHAVIOR]").ToArray();
            foreach (var trigger in Nested(action, "[TRIGGER]").Where(t => Has(t, "[ON END CINEMATIC]")))
            {
                if (!Sections(trigger).TryGetValue("[DO BEHAVIOR]", out var commands)) continue;
                foreach (var command in commands)
                {
                    if (command is not [string name, int index] || name != "CHECKUP OBJECT" || index < 0 || index >= behaviors.Length) continue;
                    foreach (var move in Nested(behaviors[index], "[MOVE MAP]"))
                    {
                        if (!Has(move, "[IS FORCE]") || !Has(move, "[IS IGNORE STATE CHECK]")) continue;
                        var position = One(Sections(move), "[POS]");
                        if (position is not [int x, int y, int px, int py, int mode] || mode != 0 ||
                            x is < 0 or > 255 || y is < 0 or > 255 || px is < 0 or > 32767 || py is < 0 or > 32767 ||
                            (x == source.X && y == source.Y) || !cells.Any(c => c.X == x && c.Y == y)) continue;
                        result.Add((source.X, source.Y, x, y));
                    }
                }
            }
        }
        return result.Order().ToArray();
    }

    private static void ValidateQuestAlternativeClearMaps(IEnumerable<QuestAdventureRoom> rooms, QuestClearCondition? condition)
    {
        if (condition == null) return;
        var scenes = rooms.SelectMany(r => r.Scenes).ToArray();
        foreach (int map in condition.Alternatives)
        {
            var scene = scenes.SingleOrDefault(s => s.Map.MapId == map);
            if (scene == null || (scene.Map.Records.Length <= scene.NonBlockingEntities.Length && scene.ClearSignalEntities.Length == 0))
                throw Bad("No proven alternative clear-condition signal");
        }
    }
}

internal static class Cn110QuestClearConditions
{
    // Reconstructed compatibility gate. Existing RoomClear, scene return and settlement ownership still apply.
    public static bool IsAlternative(QuestAdventureState run) => run.Profile.AlternativeClearMaps.Contains(run.CurrentRoom.Map.MapId);
}
