using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Hall values read from the installed PVF; native row +0x20 is its final day field times 86400.</summary>
public sealed class Cn115PvfGuildHallRules : IGuildHallRules
{
    public const string ScriptPath = "etc/guildreform.etc";
    public sealed record Level(long NpcId, int Number, int RequiredTier, int GrantedTier,
        int GuildLevel, long Fund, long Crystal, int UpgradeDays);
    private readonly Dictionary<(long Npc, int Level), Level> levels;
    private readonly Dictionary<int, long> dailyPrices;
    private readonly Dictionary<int, GuildNpcContract[]> contracts;
    private readonly HashSet<long> contractNpcs;
    private readonly (long Experience, int Tier, int Level)[] experience;
    private readonly int unitSeconds;

    private Cn115PvfGuildHallRules(Dictionary<(long, int), Level> levels, Dictionary<int, long> prices,
        Dictionary<int, GuildNpcContract[]> contracts, HashSet<long> contractNpcs,
        (long Experience, int Tier, int Level)[] experience, long maxCrystal, int maxDays, int unitSeconds)
    {
        this.levels = levels; dailyPrices = prices; this.experience = experience;
        this.contracts = contracts; this.contractNpcs = contractNpcs;
        MaxCrystal = maxCrystal; MaxContractDays = maxDays; this.unitSeconds = unitSeconds;
        Levels = Array.AsReadOnly(levels.Values.OrderBy(v => v.NpcId).ThenBy(v => v.Number).ToArray());
    }
    public bool IsAvailable => true;
    public IReadOnlyList<Level> Levels { get; }
    public long MaxCrystal { get; }
    public int MaxContractDays { get; }
    public long ContractPricePerDay(int tier) => dailyPrices.GetValueOrDefault(tier, -1);
    public bool TryContract(long npcId, int level, int optionIndex, out GuildNpcContract option)
    {
        option = default;
        if (!contractNpcs.Contains(npcId) || !levels.ContainsKey((npcId, level)) || optionIndex < 0
            || !contracts.TryGetValue(level, out var options) || optionIndex >= options.Length) return false;
        option = options[optionIndex];
        return true;
    }
    public int MaxLevel(long npcId) => levels.Keys.Where(k => k.Npc == npcId).Select(k => k.Level).DefaultIfEmpty(0).Max();
    public int TierForExperience(long value)
    {
        if (value < 0) return 0;
        // Native 0x849135b..0x8491374 stores each PVF value as the row's upper bound,
        // with lower = previous upper + 1. Zero XP is the initial row; cap at the last.
        foreach (var row in experience)
            if (value <= row.Experience) return row.Tier;
        return experience[^1].Tier;
    }
    // The local holding cap uses the ordinal of the current PVF level row.
    public int LevelOrdinal(long value)
    {
        if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
        for (int i = 0; i < experience.Length; i++)
            if (value <= experience[i].Experience) return i + 1;
        return experience.Length;
    }

    public long MinimumExperienceForGuildLevel(int tier, int level)
    {
        long previous = 0;
        foreach (var row in experience)
        {
            if (row.Tier == tier && row.Level == level)
                return previous == 0 ? 0 : checked(previous + 1);
            previous = row.Experience;
        }
        return -1;
    }
    public bool TryLevel(long npcId, int level, out GuildNpcLevel result)
    {
        result = default;
        if (!levels.TryGetValue((npcId, level), out var row)) return false;
        result = new(npcId, level, row.RequiredTier, row.GrantedTier,
            checked((long)row.UpgradeDays * unitSeconds), row.Fund, row.Crystal)
            { UpgradeRequiredGuildLevel = row.GuildLevel };
        return true;
    }

    public static Cn115PvfGuildHallRules Parse(IReadOnlyList<PvfToken> source, int upgradeUnitSeconds = 86400)
    {
        if (upgradeUnitSeconds < 0 || upgradeUnitSeconds > 86400) throw new ArgumentOutOfRangeException(nameof(upgradeUnitSeconds));
        string[] t = source.Select(v => v.IsInteger ? v.Bits.ToString(CultureInfo.InvariantCulture)
            : v.Text ?? throw new InvalidDataException("Unsupported guild PVF token")).ToArray();
        int Index(string tag, int start = 0) => Array.IndexOf(t, tag, start);
        int End(string tag, int start) { int end = Index(tag, start); return end >= start ? end : throw new InvalidDataException("Missing " + tag); }
        string[] Block(string tag, bool implicitStart = false)
        {
            int begin = Index("[" + tag + "]"), end = End("[/" + tag + "]", Math.Max(0, begin));
            if (begin < 0 && !implicitStart) throw new InvalidDataException("Missing " + tag);
            return t[(begin + 1)..end];
        }
        long Number(string value, bool positive = false)
        {
            if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long n) || n < (positive ? 1 : 0))
                throw new InvalidDataException("Invalid guild numeric value");
            return n;
        }
        int Tier(string value) => value switch { "low class"=>1,"mid class"=>2,"high class"=>3,"guardian"=>4,"conqueror"=>5,_=>throw new InvalidDataException("Unknown guild tier") };
        long Scalar(string tag)
        {
            int i = Index("[" + tag + "]");
            if (i < 0 || i + 1 >= t.Length) throw new InvalidDataException("Missing " + tag);
            return Number(t[i + 1], true);
        }
        string[] exp = Block("guild level exp", true);
        if (exp.Length == 0 || exp.Length % 3 != 0) throw new InvalidDataException("Invalid guild experience rows");
        var thresholds = new List<(long Experience, int Tier, int Level)>();
        long prior = -1;
        for (int i = 0; i < exp.Length; i += 3)
        {
            int tier = Tier(exp[i]), level = checked((int)Number(exp[i + 1], true)); long value = Number(exp[i + 2], true);
            if (value <= prior) throw new InvalidDataException("Unordered guild experience");
            thresholds.Add((value, tier, level)); prior = value;
        }
        var rows = new Dictionary<(long, int), Level>();
        var contractNpcs = new HashSet<long>();
        int npcStart = Index("[npc info]"), npcEnd = End("[/npc info]", Math.Max(0, npcStart));
        if (npcStart < 0) throw new InvalidDataException("Missing NPC rules");
        for (int i = npcStart + 1; i < npcEnd; i++)
        {
            if (t[i] != "[npc index]") continue;
            if (i + 1 >= npcEnd) throw new InvalidDataException("Missing NPC id");
            long npc = Number(t[++i], true);
            int next = Index("[npc index]", i + 1); if (next < 0 || next > npcEnd) next = npcEnd;
            int contract = Index("[contract type]", i + 1);
            int begin = Index("[level info]", i + 1);
            if (contract < 0 || contract + 1 >= next || (t[contract + 1] != "free" && t[contract + 1] != "contract") || begin < 0 || begin >= next)
                throw new InvalidDataException("Incomplete NPC rule");
            if (t[contract + 1] == "contract") contractNpcs.Add(npc);
            int end = End("[/level info]", begin);
            if (end >= next || (end - begin - 1) == 0 || (end - begin - 1) % 9 != 0) throw new InvalidDataException("Invalid NPC level rows");
            for (int k = begin + 1; k < end; k += 9)
            {
                if (t[k + 4] != "public funds" || t[k + 6] != "guild crystal") throw new InvalidDataException("Unknown guild cost currency");
                int level = checked((int)Number(t[k], true));
                var row = new Level(npc, level, Tier(t[k + 1]), Tier(t[k + 2]), checked((int)Number(t[k + 3])),
                    Number(t[k + 5]), Number(t[k + 7]), checked((int)Number(t[k + 8])));
                if (!rows.TryAdd((npc, level), row)) throw new InvalidDataException("Duplicate NPC level");
            }
            i = next - 1;
        }
        if (rows.Count == 0) throw new InvalidDataException("Empty NPC rules");
        string[] prices = Block("npc contract info");
        if (prices.Length == 0 || prices.Length % 3 != 0) throw new InvalidDataException("Invalid contract prices");
        var allPrices = new Dictionary<(int Level, int Days), long>();
        var options = new Dictionary<int, List<GuildNpcContract>>();
        for (int i = 0; i < prices.Length; i += 3)
        {
            int level = checked((int)Number(prices[i], true)), days = checked((int)Number(prices[i + 1], true));
            long price = Number(prices[i + 2]);
            if (!allPrices.TryAdd((level, days), price)) throw new InvalidDataException("Duplicate contract price");
            if (!options.TryGetValue(level, out var list)) options[level] = list = new();
            list.Add(new(days, price)); // Native parser preserves PVF order; index is zero-based.
        }
        var daily = allPrices.Where(p => p.Key.Days == 1).ToDictionary(p => p.Key.Level, p => p.Value);
        return new(rows, daily, options.ToDictionary(p => p.Key, p => p.Value.ToArray()), contractNpcs,
            thresholds.ToArray(), Scalar("guild crystal max"), checked((int)Scalar("npc contract limit days")), upgradeUnitSeconds);
    }
}

/// <summary>Loads after PVF initialization too; a failed source is diagnosed once, never replaced by prices.</summary>
public sealed class Cn115LiveGuildHallRules : IGuildHallRules
{
    private readonly object gate = new();
    private PvfGameContent? seen;
    private Cn115PvfGuildHallRules? loaded;
    public string Diagnostic { get; private set; } = "PVF not initialized";
    private Cn115PvfGuildHallRules? Current
    {
        get
        {
            lock (gate)
            {
                var current = PvfGameContent.Current;
                if (current == null) return null;
                if (ReferenceEquals(seen, current)) return loaded;
                seen = current;
                try
                {
                    // Native 0x849111e multiplies the final level-row field by 86400.
                    loaded = Cn115PvfGuildHallRules.Parse(current.Source.Read(Cn115PvfGuildHallRules.ScriptPath));
                    Diagnostic = "PVF loaded; native upgrade days mapped to seconds";
                }
                catch (Exception ex) when (ex is IOException or PvfFormatException or ArgumentException or OverflowException)
                { loaded = null; Diagnostic = ex.GetType().Name + ": " + ex.Message; }
                return loaded;
            }
        }
    }
    public bool IsAvailable => Current != null;
    public long MaxCrystal => Current?.MaxCrystal ?? 0;
    public int MaxContractDays => Current?.MaxContractDays ?? 0;
    public long ContractPricePerDay(int tier) => Current?.ContractPricePerDay(tier) ?? -1;
    public bool TryContract(long npcId, int level, int optionIndex, out GuildNpcContract option)
    { var rules = Current; option = default; return rules != null && rules.TryContract(npcId, level, optionIndex, out option); }
    public int TierForExperience(long experience) => Current?.TierForExperience(experience) ?? 0;
    public long MinimumExperienceForGuildLevel(int tier, int level) => Current?.MinimumExperienceForGuildLevel(tier, level) ?? -1;
    public int MaxLevel(long npcId) => Current?.MaxLevel(npcId) ?? 0;
    public bool TryLevel(long npcId, int level, out GuildNpcLevel result)
    { var rules = Current; result = default; return rules != null && rules.TryLevel(npcId, level, out result); }
}
