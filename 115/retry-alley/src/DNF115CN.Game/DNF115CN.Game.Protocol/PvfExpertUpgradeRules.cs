using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Independent expert experience and character-level ceilings for machine upgrading.</summary>
public sealed class PvfExpertUpgradeRules
{
    private readonly Dictionary<ExpertJobCn115, int[]> thresholds = new();
    public IReadOnlyList<byte> CharacterLevels { get; }
    public PvfExpertUpgradeRules(PvfContentSource source) : this(source.Read) { }
    public PvfExpertUpgradeRules(Func<string, IReadOnlyList<PvfToken>> read)
    {
        var limits = Section(read("character/expertjob.etc"), "[expertjob level limit]");
        if (limits.Count == 0 || limits.Count % 2 != 0 || limits.Count > 510)
            throw new InvalidDataException("Missing expert character-level ceilings");
        var levels = new List<byte>();
        for (int i = 0; i < limits.Count; i += 2)
        {
            if (limits[i].Kind != 0 || limits[i].Bits != i / 2 + 1
                || limits[i + 1].Kind != 0 || limits[i + 1].Bits is < 1 or > 255
                || (levels.Count > 0 && limits[i + 1].Bits < levels[^1]))
                throw new InvalidDataException("Invalid expert character-level ceiling row");
            levels.Add((byte)limits[i + 1].Bits);
        }
        CharacterLevels = levels.AsReadOnly();
        var index = read("list/expertjob.lst");
        if (index.Count == 0 || index.Count % 2 != 0) throw new InvalidDataException("Invalid expert index");
        for (int i = 0; i < index.Count; i += 2)
        {
            if (index[i].Kind != 0 || index[i].Bits is < 1 or > 4 || string.IsNullOrWhiteSpace(index[i + 1].Text))
                throw new InvalidDataException("Invalid expert index row");
            var rows = Section(read(index[i + 1].Text!), "[expertness exp]");
            if (rows.Count == 0 || rows.Count % 3 != 0 || rows.Count / 3 != levels.Count)
                throw new InvalidDataException("Missing expert experience rows");
            var values = new List<int>();
            for (int j = 0; j < rows.Count; j += 3)
            {
                if (rows[j].Kind != 0 || rows[j].Bits <= 0 || rows[j + 1].Kind != 0
                    || rows[j + 2].Kind != 8 || string.IsNullOrWhiteSpace(rows[j + 2].Text)
                    || (values.Count > 0 && rows[j].Bits <= values[^1]))
                    throw new InvalidDataException("Invalid expert experience row");
                values.Add(rows[j].Bits);
            }
            if (!thresholds.TryAdd((ExpertJobCn115)index[i].Bits, values.ToArray()))
                throw new InvalidDataException("Duplicate expert experience table");
        }
    }
    public int MinimumExperience(ExpertJobCn115 job, int level)
    {
        if (!thresholds.TryGetValue(job, out var steps) || level < 1 || level > steps.Length)
            throw new InvalidDataException("无效副职业或等级");
        return level == 1 ? 0 : steps[level - 2];
    }
    public int ExperienceLevel(ExpertJobCn115 job, long experience)
    {
        if (experience < 0 || experience > uint.MaxValue || !thresholds.TryGetValue(job, out var values)) return 0;
        for (int i = 0; i < values.Length; i++) if (experience < values[i]) return i + 1;
        return values.Length;
    }
    public int AllowedLevel(ExpertJobCn115 job, long experience, byte characterLevel)
    {
        int expertLevel = ExperienceLevel(job, experience);
        if (expertLevel == 0) return 0;
        int allowed = 0;
        for (int i = 0; i < CharacterLevels.Count && i < expertLevel; i++)
        {
            if (CharacterLevels[i] > characterLevel) break;
            allowed++;
        }
        return Math.Max(1, allowed);
    }
    private static IReadOnlyList<PvfToken> Section(IReadOnlyList<PvfToken> tokens, string name)
    {
        PvfToken[]? found = null;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Kind != 3 || tokens[i].Text != name) continue;
            var row = new List<PvfToken>();
            while (i + 1 < tokens.Count && tokens[i + 1].Kind != 3) row.Add(tokens[++i]);
            if (found != null && !found.SequenceEqual(row)) throw new InvalidDataException("Conflicting expert section " + name);
            found = row.ToArray();
        }
        return found ?? Array.Empty<PvfToken>();
    }
}
