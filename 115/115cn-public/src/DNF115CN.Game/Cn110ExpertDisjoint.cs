using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

// Native 12fc640 / 12fd230 / c4ba60: personal disassembler tables and rolls.
public sealed class Cn110ExpertDisjoint
{
    private sealed record Result(uint Item, double Multiplier, int Additional, int BigWin, double Percent);
    private sealed record Selection(int Group, int Lower, int Upper, uint Item, int Weight, double Divisor);
    private sealed record Group(int Lower, int Upper, double Divisor, double Bonus,
        Dictionary<(int Machine, int Rarity, int Sealed), Result> Results);
    public sealed record RollResult((uint Item, uint Count)[] Rewards, uint Experience, uint Endurance);
    private readonly Cn115DisjointRules ordinary;
    private readonly bool highGroupAt115;
    private readonly Group[] groups;
    private readonly Selection[] additional, bigWins;
    private readonly (int Min, int Max) experience, endurance;
    private readonly (double Percent, uint Item, uint Count) selfService;

    public Cn110ExpertDisjoint(PvfDocuments documents, Cn115DisjointRules ordinary, bool highGroupAt115)
    {
        this.ordinary = ordinary;
        this.highGroupAt115 = highGroupAt115;
        var tokens = documents.Tokens("character/expertjob/disjointer.exj").EnumerateArray().ToArray();
        experience = Range(tokens, "gain exp");
        endurance = Range(tokens, "endurance reduce");
        var self = Rows(tokens, "disjoint self service", 3).Single();
        if (self[0] is < 0 or > 100) throw new InvalidDataException("Invalid disassembler self-service probability");
        selfService = (self[0], Id(self[1]), Id(self[2]));
        additional = Selections(tokens, "additional result");
        bigWins = Selections(tokens, "big win result");
        var levels = new List<Group>();
        foreach (var block in PvfDisjointCatalog.Blocks(tokens, "[disjoint lv group]"))
        foreach (var group in PvfDisjointCatalog.Blocks(block, "[group]"))
        {
            if (group.Length < 2 || group[0][0].GetInt32() != 0 || group[1][0].GetInt32() != 0)
                throw new InvalidDataException("Invalid disassembler level bounds");
            int lower = group[0][1].GetInt32(), upper = group[1][1].GetInt32();
            double divisor = Rows(group, "base const", 1).Single()[0];
            double bonus = Rows(group, "additional const", 1).Single()[0];
            if (lower < 0 || upper <= lower || divisor <= 0 || bonus < 0)
                throw new InvalidDataException("Invalid disassembler group coefficients");
            var results = new Dictionary<(int, int, int), Result>();
            foreach (var r in Rows(group, "disjoint result", 8))
            {
                var key = (Integer(r[0]), Integer(r[1]), Integer(r[2]));
                var result = new Result(Id(r[3]), r[4], Integer(r[5]), Integer(r[6]), r[7]);
                if (key.Item1 < 0 || key.Item2 < 0 || key.Item3 < 0 || result.Multiplier <= 0 ||
                    result.Additional < 0 || result.BigWin < 0 || result.Percent is < 0 or > 100 ||
                    result.Additional != 0 && !additional.Any(s => s.Group == result.Additional) ||
                    result.BigWin != 0 && !bigWins.Any(s => s.Group == result.BigWin) || !results.TryAdd(key, result))
                    throw new InvalidDataException("Invalid or duplicate disassembler result");
            }
            levels.Add(new(lower, upper, divisor, bonus, results));
        }
        groups = levels.OrderBy(g => g.Lower).ToArray();
        if (groups.Length == 0 || groups.Zip(groups.Skip(1)).Any(p => p.First.Upper > p.Second.Lower))
            throw new InvalidDataException("Missing or overlapping disassembler level groups");
    }

    public RollResult Roll(PvfContentRecord equipment, InventoryItemRecord source, Cn110ExpertJobState machine,
        uint sellPermille, bool registration, Func<int, int>? random = null)
    {
        if (equipment.Id != source.Item || machine.Job != 3 || machine.MachineLevel is 0 or > 127 ||
            source.State.Length != 212 || sellPermille > 1000)
            throw new InvalidDataException("Invalid own disassembler source or machine");
        var rule = ordinary.Eligibility(equipment);
        int level = rule.MinimumLevel;
        var group = groups.SingleOrDefault(g => level == 115 && !highGroupAt115
            ? g.Lower < level && g.Upper == level : g.Lower <= level && level < g.Upper)
            ?? throw new InvalidDataException("Unsupported disassembler equipment level");
        int rarity = checked((int)PvfNpcShopCatalog.Scalar(equipment, "[rarity]"));
        if (!group.Results.TryGetValue((checked((int)machine.MachineLevel - 1), rarity,
                (source.State[19] & 128) != 0 ? 1 : 0), out var result))
            throw new InvalidDataException("No current-PVF result for this disassembler grade and item");
        random ??= RandomNumberGenerator.GetInt32;
        int Draw(int maximum)
        {
            int n = random(maximum);
            return n >= 0 && n < maximum ? n : throw new InvalidDataException("Disassembler draw outside range");
        }
        bool zero = PvfBoostUpTrainingItemRestrictions.ZeroPrice(source.State);
        bool ban = PvfPackageResultFlags.BansTradableSoul(source.State);
        // Expert mode suppresses only NPC cubes and the NPC additional pool. Souls,
        // fusion refunds, independent/event rewards and registration still run once.
        var rewards = ordinary.Roll(equipment, sellPermille, Draw, registration, zero, ban,
            source.State, expertMachine: true).ToDictionary(r => r.Item, r => r.Count);
        void Add(uint item, uint count) => rewards[item] = checked(rewards.GetValueOrDefault(item) + count);
        if (!Cn110PrimerDisjoint.Applies(rule, ban))
        {
            ulong price = (ulong)PvfNpcShopCatalog.SaleValue(equipment) * sellPermille / 1000;
            double adjusted = Math.Max(1, Math.Floor(price * (group.Bonus + 100) / 100));
            if (!zero) Add(result.Item, Math.Max(1u, checked((uint)Math.Floor(adjusted * result.Multiplier / group.Divisor))));
            bool big = Draw(1_000_000) < result.Percent * 10_000;
            int groupId = big ? result.BigWin : result.Additional;
            int grade = checked((int)PvfNpcShopCatalog.Scalar(equipment, "[grade]"));
            if (grade == 0) grade = level;
            if (grade < 0) throw new InvalidDataException("Invalid disassembler equipment grade");
            var pool = (big ? bigWins : additional).Where(s => s.Group == groupId && s.Lower <= grade && grade <= s.Upper).ToArray();
            if (pool.Length != 0)
            {
                int roll = Draw(pool.Sum(s => s.Weight));
                foreach (var row in pool)
                {
                    if (roll < row.Weight)
                    {
                        Add(row.Item, Math.Max(1u, checked((uint)Math.Floor(grade / row.Divisor))));
                        break;
                    }
                    roll -= row.Weight;
                }
            }
            if (rarity > 1 && Draw(1_000_000) < selfService.Percent * 10_000)
                Add(selfService.Item, selfService.Count);
        }
        var usage = OperationCost(Draw);
        return new(rewards.OrderBy(r => r.Key).Select(r => (r.Key, r.Value)).ToArray(), usage.Experience, usage.Endurance);
    }

    internal (uint Experience, uint Endurance) OperationCost(Func<int, int>? random)
    {
        random ??= RandomNumberGenerator.GetInt32;
        uint DrawRange((int Min, int Max) range)
        {
            if (range.Min == range.Max) return (uint)range.Min;
            int size = checked(range.Max - range.Min + 1);
            int offset = random(size);
            if ((uint)offset >= (uint)size) throw new InvalidDataException("Invalid disassembler operation draw");
            return checked((uint)(range.Min + offset));
        }
        return (DrawRange(experience), DrawRange(endurance));
    }

    private static (int, int) Range(JsonElement[] tokens, string name)
    {
        var r = Rows(tokens, name, 2).Single(); int low = Integer(r[0]), high = Integer(r[1]);
        if (low < 0 || high < low || high == int.MaxValue) throw new InvalidDataException("Invalid disassembler range " + name);
        return (low, high);
    }
    private static Selection[] Selections(JsonElement[] tokens, string name) => Rows(tokens, name, 6).Select(r =>
    {
        var row = new Selection(Integer(r[0]), Integer(r[1]), Integer(r[2]), Id(r[3]), Integer(r[4]), r[5]);
        if (row.Group <= 0 || row.Lower < 0 || row.Upper < row.Lower || row.Weight <= 0 || row.Divisor <= 0)
            throw new InvalidDataException("Invalid disassembler selection " + name);
        return row;
    }).ToArray();
    private static double[][] Rows(JsonElement[] tokens, string name, int width)
    {
        var rows = new List<double[]>(); bool found = false;
        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i][0].GetInt32() != 3 || tokens[i][1].GetString() != "[" + name + "]") continue;
            if (found) throw new InvalidDataException("Duplicate disassembler section " + name);
            found = true;
            var values = new List<double>();
            while (++i < tokens.Length && tokens[i][0].GetInt32() != 3)
            {
                if (tokens[i][0].GetInt32() is not (0 or 2) || !tokens[i][1].TryGetDouble(out double n) || !double.IsFinite(n))
                    throw new InvalidDataException("Nonnumeric disassembler field " + name);
                values.Add(n);
            }
            i--;
            if (values.Count == 0 || values.Count % width != 0) throw new InvalidDataException("Invalid disassembler row width " + name);
            rows.AddRange(values.Chunk(width));
        }
        if (!found) throw new InvalidDataException("Missing disassembler section " + name);
        return rows.ToArray();
    }
    private static int Integer(double value) => value == Math.Truncate(value) && value >= int.MinValue && value <= int.MaxValue
        ? (int)value : throw new InvalidDataException("Noninteger disassembler field");
    private static uint Id(double value) => value >= 1 && value <= int.MaxValue && value == Math.Truncate(value)
        ? (uint)value : throw new InvalidDataException("Invalid disassembler identifier");
}
