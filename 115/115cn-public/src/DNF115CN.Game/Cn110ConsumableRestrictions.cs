#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public static class Cn110ConsumableRestrictions
{
    public const string ExcludedTag = "[limit dungeon]";
    public const string ExclusiveTag = "[exclusive dungeon]";

    // RVA12a2c40: concatenate repeated groups; exclusive groups begin with a
    // tooltip marker. Presentation flags never become dungeon identities.
    public static int[] DungeonList(JsonElement sections, string tag, bool tooltip)
    {
        if (!sections.TryGetProperty(tag, out var groups)) return Array.Empty<int>();
        if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0)
            throw new InvalidDataException("Invalid consumable dungeon list " + tag);
        var result = new HashSet<int>();
        foreach (var group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("Invalid consumable dungeon list " + tag);
            int start = 0;
            if (tooltip)
            {
                if (group.GetArrayLength() == 0 || group[0].ValueKind != JsonValueKind.String ||
                    group[0].GetString() is not ("tooltip on" or "tooltip off"))
                    throw new InvalidDataException("Invalid consumable dungeon tooltip " + tag);
                start = 1;
            }
            for (int i = start; i < group.GetArrayLength(); i++)
            {
                if (!Cn110ConsumableCompatibility.Integer(group[i], out int dungeon) || dungeon < 1)
                    throw new InvalidDataException("Invalid consumable dungeon identity " + tag);
                result.Add(dungeon);
            }
        }
        return result.ToArray();
    }

    // RVA12a4120 uses the final numeric declaration when repeated values differ.
    // This is used only for cooldown and cooldown-group, not other numeric tags.
    public static int LastNumber(JsonElement sections, string tag, int fallback)
    {
        if (!sections.TryGetProperty(tag, out var groups)) return fallback;
        if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0)
            throw new InvalidDataException("Invalid numeric rule: " + tag);
        if (groups.EnumerateArray().All(g => g.ValueKind == JsonValueKind.Array && g.GetArrayLength() == 0)) return fallback;
        int result = fallback;
        foreach (var group in groups.EnumerateArray())
            if (group.ValueKind != JsonValueKind.Array || group.GetArrayLength() != 1 ||
                !Cn110ConsumableCompatibility.Integer(group[0], out result))
                throw new InvalidDataException("Invalid numeric rule: " + tag);
        return result;
    }

    public static bool PermanentMonthlyDelete(JsonElement sections, bool permanent)
    {
        if (!permanent || !sections.TryGetProperty("[monthly delete]", out var groups)) return false;
        return groups.ValueKind == JsonValueKind.Array && groups.GetArrayLength() == 1 &&
            groups[0].ValueKind == JsonValueKind.Array && groups[0].GetArrayLength() == 0;
    }

    // RVA152b730: white/exclusive lists intersect; exclusions override both.
    // A village may use an excluded-only item, but an unidentified dungeon may not.
    public static void ValidateDungeon(PvfConsumableRules.Rule rule, GameConnectionState connection)
    {
        bool restricted = rule.Dungeons.Length != 0 || rule.ExcludedDungeons.Length != 0 || rule.ExclusiveDungeons.Length != 0;
        if (!restricted) return;
        var scene = connection.QuestAdventure;
        if (scene == null)
        {
            if (rule.Dungeons.Length != 0 || rule.ExclusiveDungeons.Length != 0 ||
                connection.SceneEntrySent && !connection.TutorialReturnSent)
                throw new InvalidDataException("Consumable requires its current dungeon identity");
            return;
        }
        int dungeon = checked((int)scene.Profile.Id);
        if (rule.Dungeons.Length != 0 && !rule.Dungeons.Contains(dungeon) ||
            rule.ExclusiveDungeons.Length != 0 && !rule.ExclusiveDungeons.Contains(dungeon) ||
            rule.ExcludedDungeons.Contains(dungeon))
            throw new InvalidDataException("Consumable cannot be used in this dungeon");
    }
}
