using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

// Offline reconstruction: 12ff9a0/1300000/1301310, c4c5e0/c4d480.
public sealed class Cn110ManaExtraction
{
    private sealed record Result(uint Item, double Multiplier, int Additional, int BigWin, double Percent);
    private sealed record Selection(int Group, int Lower, int Upper, uint Item, int Weight, double Multiplier);
    private sealed record LevelGroup(int Lower, int Upper, Dictionary<(int Tool, int Rarity, int Sealed), Result> Results);
    public sealed record Quote((uint Item, uint Count)[] Rewards, Cn110ExpertJobChange Change);
    private readonly Cn110ExpertJobCatalog jobs;
    private readonly Cn115DisjointRules disjoint;
    private readonly LevelGroup[] groups;
    private readonly Selection[] additional, bigWins;
    private readonly Dictionary<int, (int Minimum, int Maximum)> experience = new();
    private readonly uint resultItem;
    private readonly int divisor;

    public Cn110ManaExtraction(PvfDocuments documents, Cn110ExpertJobCatalog jobs, Cn115DisjointRules disjoint)
    {
        this.jobs = jobs;
        this.disjoint = disjoint;
        if (!jobs.Jobs.TryGetValue(1, out var enchanter)) throw new InvalidDataException("Missing enchanter profession");
        var tokens = documents.Tokens(enchanter.Path).EnumerateArray().ToArray();
        var header = Rows(tokens, "enchanter extraction result item", 2).Single();
        resultItem = Id(header[0]); divisor = Integer(header[1]);
        if (divisor <= 0) throw new InvalidDataException("Invalid mana extraction divisor");
        additional = Selections(tokens, "additional result");
        bigWins = Selections(tokens, "big win result");
        foreach (var row in Rows(tokens, "extract exp", 3))
        {
            int tool = checked((int)Id(row[0])), low = Integer(row[1]), high = Integer(row[2]);
            if (low < 0 || high < low || high == int.MaxValue || !experience.TryAdd(tool, (low, high)))
                throw new InvalidDataException("Invalid mana extraction experience range");
        }
        var levels = new List<LevelGroup>();
        foreach (var block in PvfDisjointCatalog.Blocks(tokens, "[extraction lv group]"))
        foreach (var group in PvfDisjointCatalog.Blocks(block, "[group]"))
        {
            if (group.Length < 2 || group[0][0].GetInt32() != 0 || group[1][0].GetInt32() != 0)
                throw new InvalidDataException("Invalid mana extraction level group");
            int lower = group[0][1].GetInt32(), upper = group[1][1].GetInt32();
            if (lower < 0 || upper <= lower) throw new InvalidDataException("Invalid mana extraction level bounds");
            levels.Add(new(lower, upper, Results(group)));
        }
        if (levels.Count == 0) levels.Add(new(0, int.MaxValue, Results(tokens)));
        groups = levels.OrderBy(g => g.Lower).ToArray();
        if (groups.Zip(groups.Skip(1)).Any(p => p.First.Upper > p.Second.Lower))
            throw new InvalidDataException("Overlapping mana extraction groups");
    }

    private Dictionary<(int, int, int), Result> Results(JsonElement[] tokens)
    {
        var results = new Dictionary<(int, int, int), Result>();
        foreach (var r in Rows(tokens, "extraction result", 8))
        {
            var key = (checked((int)Id(r[0])), checked((int)Id(r[1], true)), Integer(r[2]));
            var value = new Result(Id(r[3]), r[4], Integer(r[5]), Integer(r[6]), r[7]);
            if (key.Item3 is < 0 or > 1 || value.Item != resultItem || value.Multiplier <= 0 ||
                value.Additional < 0 || value.BigWin < 0 || value.Percent is < 0 or > 100 || !experience.ContainsKey(key.Item1) ||
                value.Additional != 0 && !additional.Any(s => s.Group == value.Additional) ||
                value.BigWin != 0 && !bigWins.Any(s => s.Group == value.BigWin) || !results.TryAdd(key, value))
                throw new InvalidDataException("Invalid or duplicate mana extraction result");
        }
        return results;
    }

    private static Selection[] Selections(JsonElement[] tokens, string name) => Rows(tokens, name, 6).Select(r =>
    {
        var s = new Selection(Integer(r[0]), Integer(r[1]), Integer(r[2]), Id(r[3]), Integer(r[4]), r[5]);
        if (s.Group <= 0 || s.Lower < 0 || s.Upper < s.Lower || s.Weight <= 0 || s.Multiplier <= 0)
            throw new InvalidDataException("Invalid mana extraction selection " + name);
        return s;
    }).ToArray();

    // Scalar sections contain numeric rows; nested group blocks are handled separately above.
    private static double[][] Rows(JsonElement[] tokens, string name, int width)
    {
        var found = new List<double[]>();
        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i][0].GetInt32() != 3 || tokens[i][1].GetString() != "[" + name + "]") continue;
            var numbers = new List<double>();
            while (++i < tokens.Length && tokens[i][0].GetInt32() != 3)
            {
                int kind = tokens[i][0].GetInt32();
                if (kind is not (0 or 2) || !tokens[i][1].TryGetDouble(out double n) || !double.IsFinite(n))
                    throw new InvalidDataException("Nonnumeric mana extraction field " + name);
                numbers.Add(n);
            }
            i--;
            if (found.Count != 0 || numbers.Count == 0 || numbers.Count % width != 0)
                throw new InvalidDataException("Invalid mana extraction row width " + name);
            found.AddRange(numbers.Chunk(width));
        }
        if (found.Count == 0) throw new InvalidDataException("Missing mana extraction section " + name);
        return found.ToArray();
    }
    private static int Integer(double value) => value == Math.Truncate(value) && value >= int.MinValue && value <= int.MaxValue
        ? (int)value : throw new InvalidDataException("Noninteger mana extraction field");
    private static uint Id(double value, bool allowZero = false) => value >= (allowZero ? 0 : 1) && value <= int.MaxValue && value == Math.Truncate(value)
        ? (uint)value : throw new InvalidDataException("Invalid mana extraction identifier");

    public Quote Roll(PvfContentRecord equipment, InventoryItemRecord source, PvfContentRecord tool,
        Cn110ExpertJobState before, byte level, uint sellPermille, Func<int, int>? draw = null)
    {
        var toolRule = PvfStackableInventoryRules.Read(tool);
        var expert = Values(tool, "[expertjob only]");
        var extract = Values(tool, "[enchanter extraction]");
        if (equipment.Id != source.Item || before.Job != 1 || sellPermille > 1000 || toolRule.Type != "[unlimited town and dungeon]" ||
            expert.Length != 2 || expert[0].ValueKind != JsonValueKind.String || expert[0].GetString() != "enchanter" ||
            !expert[1].TryGetInt32(out int needed) || needed <= 0 || jobs.Level(before, level) < needed ||
            level < PvfNpcShopCatalog.Scalar(tool, "[minimum level]") || extract.Length != 1 || !extract[0].TryGetInt32(out int extraction) || extraction < 0)
            throw new InvalidDataException("Tool or profession cannot extract this equipment");
        var equipmentRule = disjoint.Eligibility(equipment);
        if (equipmentRule.Type is "[odd]" or "[charm]" or "[name tag]" or "[title name]")
            throw new InvalidDataException("Equipment has no mana extraction route");
        var group = groups.SingleOrDefault(g => equipmentRule.MinimumLevel >= g.Lower && equipmentRule.MinimumLevel < g.Upper)
            ?? throw new InvalidDataException("Missing mana extraction level group");
        // Native Rule+0x18 is Item (143bea0), not the stackable-type parameter.
        int toolId = checked((int)toolRule.Item), rarity = checked((int)PvfNpcShopCatalog.Scalar(equipment, "[rarity]"));
        if (source.State.Length != 212 || !group.Results.TryGetValue((toolId, rarity, (source.State[19] & 128) != 0 ? 1 : 0), out var result) ||
            !experience.TryGetValue(toolId, out var xp)) throw new InvalidDataException("Missing extraction result for this tool and equipment");
        draw ??= RandomNumberGenerator.GetInt32;
        int Draw(int max) { int n = draw(max); return n >= 0 && n < max ? n : throw new InvalidDataException("Extraction draw outside range"); }
        var rewards = new Dictionary<uint, uint>();
        void Add(uint item, uint count) => rewards[item] = checked(rewards.GetValueOrDefault(item) + count);
        ulong price = PvfBoostUpTrainingItemRestrictions.ZeroPrice(source.State) ? 0 : (ulong)PvfNpcShopCatalog.SaleValue(equipment) * sellPermille / 1000;
        Add(result.Item, Math.Max(1u, checked((uint)Math.Floor(Math.Max(1ul, price) * result.Multiplier / divisor))));
        int grade = checked((int)PvfNpcShopCatalog.Scalar(equipment, "[grade]"));
        grade = Math.Max(1, grade == 0 ? equipmentRule.MinimumLevel : grade);
        bool big = Draw(1_000_000) < result.Percent * 10_000;
        int selectedGroup = big ? result.BigWin : result.Additional;
        var pool = (big ? bigWins : additional).Where(s => s.Group == selectedGroup && grade >= s.Lower && grade <= s.Upper).ToArray();
        if (selectedGroup != 0 && pool.Length == 0) throw new InvalidDataException("Missing extraction selection at this grade");
        if (pool.Length != 0)
        {
            int roll = Draw(pool.Sum(s => s.Weight));
            foreach (var s in pool)
            {
                if (roll < s.Weight) { Add(s.Item, Math.Max(1u, checked((uint)Math.Floor(grade * s.Multiplier)))); break; }
                roll -= s.Weight;
            }
        }
        uint increase = checked((uint)(xp.Minimum + (xp.Minimum == xp.Maximum ? 0 : Draw(checked(xp.Maximum - xp.Minimum + 1)))));
        uint cap = Math.Max(before.Experience, checked((uint)jobs.Jobs[1].Thresholds[^1]));
        var after = before with { Experience = checked((uint)Math.Min(cap, (ulong)before.Experience + increase)) };
        return new(rewards.OrderBy(r => r.Key).Select(r => (r.Key, r.Value)).ToArray(), new(before, after, level));
    }

    private static JsonElement[] Values(PvfContentRecord item, string key) => item.Sections.TryGetProperty(key, out var groups) &&
        groups.GetArrayLength() == 1 ? groups[0].EnumerateArray().ToArray() : [];
}
