using System;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class PvfQuestChain
{
    private const ushort EmberGuide = 23146;
    private const uint EmberFame = 98455;
    private const string EmberPath = "contents/2026/defianceofafterglow/quest/guide/defianceofafterglow_guide.qst";

    private static PvfQuestObjectives.ParseResult ReadEmberGuide(PvfContentRecord record)
    {
        const string type = "[clear max 9 dungeon]";
        var s = record.Sections;
        bool Row(string key, params object[] values) =>
            s.TryGetProperty(key, out var groups) && groups.ValueKind == JsonValueKind.Array &&
            groups.GetArrayLength() == 1 && JsonElement.DeepEquals(groups[0], JsonSerializer.SerializeToElement(values));

        if (!record.Path.Replace('\\', '/').Equals(EmberPath, StringComparison.OrdinalIgnoreCase) ||
            !Row("[type]", type) || !Row("[sub type]", -1) || !Row("[int data]", -1, -1) ||
            !Row("[level]", 115, 10000) || !Row("[fame value]", EmberFame) || !Row("[synchronization account quest]", 1) ||
            !Row("[trigger schema]", "A", 1) || !Row("[trigger match rule]", 100005311, -1, 1, "A", 100005312, -1, 1, "A"))
            return new(type, null, "Unverified Defiance of Afterglow guide or trigger");
        return new(type, new PvfQuestObjectives.ClearDungeon([new(100005311, -1), new(100005312, -1)], 1), null);
    }
}
