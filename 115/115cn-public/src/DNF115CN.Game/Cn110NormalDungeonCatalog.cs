using System;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Game.Protocol;

internal static class Cn110NormalDungeonCatalog
{
    // These two ordinary families are distinct from paid Seon and legion content.
    internal static bool IsLevel110(string path) =>
        path.StartsWith("contents/2022/110levelnormaldungeon/", StringComparison.OrdinalIgnoreCase);

    internal static bool IsModernOrdinary(string path) => IsLevel110(path) ||
        path.StartsWith("contents/2023/seon/normal_dungeon/dungeon/", StringComparison.OrdinalIgnoreCase);

    // The disconnected side room exists in the native catalog. It must never make
    // a disconnected boss or an arbitrary unreachable combat room admissible.
    internal static bool OnlyAuxiliaryRoom(IEnumerable<PvfAdventureBuilder.Cell> cells,
        HashSet<(int, int)> reached, (int, int) boss) =>
        reached.Contains(boss) && cells.Where(c => !reached.Contains(c.Key)).All(c => c.Map is 400004859 or 100012718 or 100012736 or 100012754 or 100012757);

    internal static QuestAdventureProfile ForMaze(QuestAdventureProfile profile, Dictionary<string, List<object[]>> fields,
        int maze, int mazeCount, string fingerprint)
    {
        bool reference = string.Equals(fingerprint, "4e1eca11f8ae44eaccc51e2194315cf4d0adc7bcdc191b3c6c881636cd7c0435", StringComparison.OrdinalIgnoreCase);
        if (reference && mazeCount > 1 && maze >= 0 && maze < mazeCount)
        {
            // Each (dungeon, maze) below matched the v95 entry, info, room bodies and exits.
            int mask = (profile.Id, maze) switch
            {
                (31 or 32 or 34 or 52 or 130 or 7130 or 7132 or 7134 or 7136, 0) => 3,
                (41 or 86 or 87 or 92 or 93, 0) => 7,
                (>= 70 and <= 72 or >= 74 and <= 77 or 240 or >= 310 and <= 314 or
                    291100268 or 291100293 or 291100308 or 291100309 or 291100317 or 291100319, 0) => 15,
                (100000522 or 100000524 or 100000525, <= 3) or (100000523, <= 5) => 5,
                _ => 0
            };
            if (mask != 0)
                return ApplyDifficulty(profile, fields, mask, true);
        }
        return Difficulty(profile, fields, reference && mazeCount == 1);
    }

    internal static QuestAdventureProfile Difficulty(QuestAdventureProfile profile, Dictionary<string, List<object[]>> fields, bool referenceSingleMaze = false)
    {
        bool useDefaults = referenceSingleMaze && !fields.ContainsKey("[difficulty level]") &&
            !fields.ContainsKey("[difficulty]") && !fields.ContainsKey("[difficulty size]") &&
            !fields.ContainsKey("[designate dungeon difficulty]") && !fields.ContainsKey("[difficulty another dungeon]") &&
            !fields.ContainsKey("[difficulty party value]");
        return ApplyDifficulty(profile, fields, VerifiedMask(profile.Id), useDefaults);
    }

    private static QuestAdventureProfile ApplyDifficulty(QuestAdventureProfile profile, Dictionary<string, List<object[]>> fields,
        int mask, bool useDefaults)
    {
        if (mask == 0) return profile;
        var allowed = profile.EntryDifficulties.ToHashSet();
        if (useDefaults)
            for (byte slot = 0; slot < 5; slot++)
                if ((mask & (1 << slot)) != 0) allowed.Add(slot);

        object[]? levels = Consistent("[difficulty level]");
        if (levels is { Length: > 0 and <= 5 } && levels.All(v => v is 0 or 1))
            for (byte i = 0; i < levels.Length; i++)
                if ((mask & (1 << i)) != 0 && levels[i] is 1) allowed.Add(i);

        foreach (var tag in new[] { "[difficulty]", "[designate dungeon difficulty]" })
            if (fields.TryGetValue(tag, out var fixedRows) && fixedRows.Count == 1 &&
                fixedRows[0] is [int fixedMode] && fixedMode is >= 0 and <= 4 && (mask & (1 << fixedMode)) != 0)
                allowed.Add((byte)fixedMode);
        Dictionary<byte, byte>? partyModes = null;
        var values = Consistent("[difficulty party value]");
        if (levels is { Length: > 0 and <= 5 } && levels.All(v => v is 0 or 1) &&
            values != null && values.Length == levels.Length)
        {
            var entries = Enumerable.Range(0, levels.Length)
                .Where(i => levels[i] is 1 && allowed.Contains((byte)i) && values[i] is int value && value is >= 0 and <= 4)
                .GroupBy(i => (byte)(int)values[i]);
            partyModes = entries.Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => (byte)g.Single());
        }
        return profile with { EntryDifficulties = allowed.Order().ToArray(), PartyDifficultyValues = partyModes };

        object[]? Consistent(string tag) =>
            fields.TryGetValue(tag, out var rows) && rows.Count > 0 && rows.Skip(1).All(r => r.SequenceEqual(rows[0]))
                ? rows[0] : null;
    }
    // Per-dungeon upper bound from matching CN110 Ordinary profiles. The active
    // DGN must independently declare the enabled positions or fixed difficulty.
    private static int VerifiedMask(uint id) => id switch
    {
        >= 31 and <= 32 or >= 34 and <= 36 or >= 50 and <= 53 or >= 130 and <= 135 => 3,
        >= 150 and <= 154 or 9619 or 100000002 => 3,
        >= 5054 and <= 5062 or >= 5064 and <= 5065 or 5096 or >= 5310 and <= 5313 => 5,
        >= 9501 and <= 9508 or >= 9511 and <= 9517 or >= 9524 and <= 9526 or >= 9531 and <= 9533 => 5,
        >= 9535 and <= 9541 or >= 9551 and <= 9558 or >= 9561 and <= 9563 or >= 9565 and <= 9566 => 5,
        >= 9572 and <= 9578 or 9583 or >= 9591 and <= 9597 or >= 9599 and <= 9607 => 5,
        >= 100000153 and <= 100000155 or >= 100003016 and <= 100003019 or >= 100003940 and <= 100003941 or >= 100003944 and <= 100003946 => 5,
        100003951 or >= 100003954 and <= 100003955 or >= 100005267 and <= 100005268 => 5,
        >= 40 and <= 43 or >= 80 and <= 85 or >= 88 and <= 89 or 141 => 7,
        9615 or >= 100000176 and <= 100000177 => 7,
        >= 100000178 and <= 100000181 => 13,
        >= 101 and <= 104 or 7500 or >= 9611 and <= 9614 => 15,
        9534 or 100002676 or >= 100002705 and <= 100002706 or >= 100002950 and <= 100002953 => 31,
        >= 100002962 and <= 100002965 or 100002969 or 100002974 or >= 100003306 and <= 100003311 or 100005064 => 31,
        >= 400001565 and <= 400001567 => 31,
        _ => 0
    };
}
