using System;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

// Native 13eb9a0/13ef400: a town range may start a scenario instead of completing in town.
public static class Cn110QuestScenarios
{
    public static PvfQuestObjectives.ParseResult ParseTownRange(JsonElement sections, JsonElement types, int[] bounds)
    {
        PvfQuestObjectives.DungeonEntrance? entrance = null;
        if (sections.TryGetProperty("[move to dungeon]", out _))
        {
            var dungeon = Integers(sections, "[dungeon]");
            var location = Integers(sections, "[int datas]");
            if (dungeon is not { Length: 1 } || dungeon[0] <= 0 || location is not { Length: 2 } ||
                location.Any(n => n < 0) || types.GetArrayLength() != 2 ||
                types[1].ValueKind != JsonValueKind.Array || types[1].GetArrayLength() != 1 ||
                types[1][0].ValueKind != JsonValueKind.String || types[1][0].GetString() != "arrive in town")
                return new("[reach the range]", null, "Ambiguous town range scenario entrance");
            entrance = new(dungeon[0], location[0], location[1]);
        }
        return new("[reach the range]", new PvfQuestObjectives.TownRange(bounds[0], bounds[1], bounds[2], bounds[3], bounds[4], bounds[5])
            { Scenario = entrance }, null);
    }

    private static int[]? Integers(JsonElement sections, string key)
    {
        if (!sections.TryGetProperty(key, out var rows) || rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != 1 ||
            rows[0].ValueKind != JsonValueKind.Array) return null;
        var values = rows[0].EnumerateArray().ToArray();
        if (values.Any(v => v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out _))) return null;
        return values.Select(v => v.GetInt32()).ToArray();
    }

    // Native ab1280: the authored scene must exist, including a nonzero cinematic, before routing it.
    public static bool MatchesAdventure(PvfQuestObjectives.TownRange range, uint dungeon, uint map, int scene) =>
        range.Scenario is { } entrance && entrance.Dungeon == dungeon && map != 0 && scene > 0;

    // Native 105b790: completion callback is accepted inside the assigned scenario at difficulty zero.
    public static bool CanComplete(PvfQuestObjectives.DungeonEntrance entrance, PvfQuestObjectives.Run? run) =>
        run is { } observed && observed.Dungeon == entrance.Dungeon && observed.Difficulty == 0;
}
