using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

internal static class Cn110OrdinaryAdmissionWave4
{
    // A tracked daily can be echoed in C16 even though the intended room is
    // the paid ordinary route. Never reinterpret a story or an unrelated quest.
    internal static bool IsTrackedDaily(PvfGameContent? live, Cn115DungeonEntry entry)
    {
        if (live == null || entry.Mode != 0 || entry.Practice || entry.Quest == 0 || entry.Dungeon > int.MaxValue ||
            !live.Documents.Index("dungeon").TryGetValue(checked((int)entry.Dungeon), out var dungeon) ||
            !live.Documents.Index("quest").TryGetValue(entry.Quest, out var quest))
            return false;
        var path = live.Documents.Resolve("dungeon", dungeon);
        if (!path.StartsWith("dungeon/anton_ordinary/", StringComparison.OrdinalIgnoreCase) &&
            !path.StartsWith("dungeon/new_luke/", StringComparison.OrdinalIgnoreCase)) return false;
        var tags = live.Source.Read(live.Documents.Resolve("quest", quest));
        if (!tags.Zip(tags.Skip(1)).Any(p => p.First.Kind == 3 && p.First.Label == "grade" && p.Second.Text == "[daily mission]")) return false;
        var rooms = PvfSpecialFields.Field(tags, "dungeon info");
        if (rooms.Count % 2 != 0 || rooms.Any(t => !t.IsInteger)) return false;
        for (int i = 0; i < rooms.Count; i += 2)
            if (rooms[i].Bits == entry.Dungeon && (rooms[i+1].Bits == -1 || rooms[i+1].Bits == entry.Difficulty))
                return true;
        return false;
    }

    internal static byte EffectiveDifficulty(QuestAdventureProfile profile, byte requested) =>
        !profile.EntryDifficulties.Contains(requested) && profile.PartyDifficultyValues is {} values && values.TryGetValue(requested, out byte mode)
            ? mode : requested;

    internal static QuestAdventureProfile[] Candidates(IEnumerable<QuestAdventureProfile> profiles, Cn115DungeonEntry entry) =>
        profiles.Where(p => p.Id == entry.Dungeon && p.EntryDifficulties.Contains(EffectiveDifficulty(p, entry.Difficulty)) &&
            (!entry.Practice || p.AllowsPractice)).ToArray();
}
