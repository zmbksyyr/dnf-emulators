using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

// Native 1.1.0 13015e0 / 1302010 / 13020a0 / 1302280. No hard-coded PVF recipe IDs.
public sealed class Cn110ExpertJobCatalog
{
    public sealed record Recipe(int Level, uint Item);
    public sealed record Rarity(int Level, byte Value, int Recipe);
    public sealed record Definition(byte Job, string Path, int[] Thresholds, Recipe[] Recipes,
        Rarity[] Rarities, int? InitialEndurance, int? ChargeLimit, (int Level, int Cost)[] RepairCosts,
        (int Minimum, int Maximum)? EnduranceReduction);

    private readonly Dictionary<byte, Definition> jobs = new();
    private readonly (int ExpertLevel, int CharacterLevel)[] limits;
    public IReadOnlyDictionary<byte, Definition> Jobs => jobs;

    public Cn110ExpertJobCatalog(PvfDocuments documents)
    {
        foreach (var (id, relative) in documents.Index("expertjob"))
        {
            if (id is < 1 or > 4) throw new InvalidDataException("Unsupported expert job index");
            string path = documents.Resolve("expertjob", relative);
            var tokens = documents.Source.Read(path);
            var sections = PvfTokens.Sections(tokens);
            var experience = sections.Where(s => s.Name == "expertness exp").SelectMany(s => s.Values).ToArray();
            if (experience.Length == 0 || experience.Length % 3 != 0 ||
                Enumerable.Range(0, experience.Length / 3).Any(i => !experience[i * 3].IsInteger))
                throw new InvalidDataException("Invalid [expertness exp] in " + path);
            int[] thresholds = experience.Chunk(3).Select(row => row[0].Bits).ToArray();
            if (thresholds[0] < 1 || thresholds.Zip(thresholds.Skip(1)).Any(pair => pair.First >= pair.Second))
                throw new InvalidDataException("Unordered [expertness exp] in " + path);
            int[] recipes = Integers(sections, "auto learn recipe");
            if (recipes.Length % 2 != 0 || recipes.Any(n => n < 0))
                throw new InvalidDataException("Invalid [auto learn recipe] in " + path);
            var rarities = new List<Rarity>();
            for (int i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].Label != "rarity") continue;
                int end = i + 1;
                while (end < tokens.Count && tokens[end].Label != "/rarity") end++;
                if (i + 1 >= tokens.Count || !tokens[i + 1].IsInteger || tokens[i + 1].Bits is < 0 or > 255 || end == tokens.Count)
                    throw new InvalidDataException("Invalid [rarity] in " + path);
                var fields = PvfTokens.Sections(tokens.Skip(i + 2).Take(end - i - 2));
                int level = Single(fields, "expert job level") ?? throw new InvalidDataException("Missing expert job rarity level");
                rarities.Add(new(level, checked((byte)tokens[i + 1].Bits), Math.Max(0, Single(fields, "recipe") ?? 0)));
                i = end;
            }
            int[] repair = Integers(sections, "endurance repair cost");
            int[] reduce = Integers(sections, "endurance reduce");
            jobs.Add((byte)id, new((byte)id, path, thresholds,
                recipes.Chunk(2).Select(row => new Recipe(row[0], checked((uint)row[1]))).ToArray(), rarities.ToArray(),
                Single(sections, "endurance initial value"), Single(sections, "limit store charge"),
                repair.Length > 0 && repair.Length % 2 == 0 && repair.All(n => n >= 0)
                    ? repair.Chunk(2).Select(r => (r[0], r[1])).ToArray() : [],
                reduce.Length == 2 && reduce[0] >= 0 && reduce[1] >= reduce[0] ? (reduce[0], reduce[1]) : null));
        }
        if (jobs.Count == 0) throw new InvalidDataException("Empty expert job list");
        int[] bounds = Integers(PvfTokens.Sections(documents.Source.Read("character/expertjob.etc")), "expertjob level limit");
        if (bounds.Length % 2 != 0) throw new InvalidDataException("Invalid [expertjob level limit]");
        limits = bounds.Chunk(2).Select(row => (ExpertLevel: row[0], CharacterLevel: row[1])).OrderBy(row => row.ExpertLevel).ToArray();
    }

    private static int[] Integers(IReadOnlyList<PvfSection> sections, string name) =>
        sections.Where(s => s.Name == name).SelectMany(s => s.Integers).ToArray();
    private static int? Single(IReadOnlyList<PvfSection> sections, string name)
    {
        int[] values = Integers(sections, name);
        return values.Length == 1 ? values[0] : null;
    }

    public Cn110ExpertJobGrant? Initial(byte job)
    {
        if (!jobs.TryGetValue(job, out var rule)) return null;
        if (job is not (1 or 3)) return new(job, 0, 0);
        return rule.InitialEndurance is > 0 ? new(job, 1, checked((uint)rule.InitialEndurance.Value)) : null;
    }

    public int Level(Cn110ExpertJobState state, byte characterLevel)
    {
        if (!jobs.TryGetValue(state.Job, out var rule)) throw new InvalidDataException("Saved expert job is absent from the current PVF");
        int level = Math.Min(rule.Thresholds.Length, 1 + rule.Thresholds.Count(n => (long)state.Experience >= n));
        int allowed = 0;
        foreach (var bound in limits)
        {
            if (allowed >= level || level < bound.ExpertLevel || characterLevel < bound.CharacterLevel) break;
            allowed++;
        }
        return Math.Min(level, Math.Max(1, allowed));
    }

    public (uint[] Recipes, byte[] Rarities) Project(Cn110ExpertJobState state, byte characterLevel)
    {
        int level = Level(state, characterLevel);
        var rule = jobs[state.Job];
        return (state.Job is 1 or 2 or 4 ? rule.Recipes.Where(r => r.Level <= level).Select(r => r.Item).Distinct().Order().ToArray() : [],
            state.Job == 1 ? rule.Rarities.Where(r => r.Level <= level).Select(r => r.Value).Distinct().Order().ToArray() : []);
    }

    public static byte? QuestJob(JsonElement sections)
    {
        if (PvfQuestChain.RewardType(sections) != "[expert job]" ||
            !sections.TryGetProperty("[reward int data]", out var rows) || rows.GetArrayLength() != 1 ||
            rows[0].GetArrayLength() != 1 || !rows[0][0].TryGetByte(out byte job) || job is < 1 or > 4) return null;
        return job;
    }
}
