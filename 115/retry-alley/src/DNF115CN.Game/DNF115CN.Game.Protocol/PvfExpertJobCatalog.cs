using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Authored expert-job definitions from list/expertjob.lst and its .exj files.</summary>
public sealed class PvfExpertJobCatalog
{
    public sealed record RepairRow(uint FullCost, int Maximum);
    public sealed record Recipe(int Slot, uint RecipeItem, uint ResultItem, byte RequiredLevel);
    public sealed record Definition(ExpertJobCn115 Job, string Path, int InitialDurability,
        IReadOnlyList<int> DurabilityReduction, IReadOnlyList<RepairRow> RepairRows,
        IReadOnlyList<Recipe> Recipes)
    {
        /// <summary>Authored player-service charge ceiling; never a recipe/NPC price.</summary>
        public uint StoreChargeLimit { get; init; }
        /// <summary>Authored abandon cost table. Its native index is applied by the caller.</summary>
        public IReadOnlyList<uint> GiveUpCosts { get; init; } = Array.Empty<uint>();
        /// <summary>Native EXJ +592 fees in authored target-level order.</summary>
        public IReadOnlyList<uint> UpgradeCosts { get; init; } = Array.Empty<uint>();
        public uint? UpgradeCostAt(int currentLevel) => currentLevel > 0 && currentLevel < UpgradeCosts.Count
            ? UpgradeCosts[currentLevel] : null;

        // Pinned menu 0x0359c1b0 case 50 indexes the +424 giveup-cost vector by
        // expertInfo.job and clamps to the final entry. Level is a separate field.
        public uint? GiveUpCost => GiveUpCosts.Count == 0 ? null
            : GiveUpCosts[Math.Min((int)Job, GiveUpCosts.Count - 1)];
        /// <summary>Raw quest identifiers authored in the clear-quests section.</summary>
        public IReadOnlyList<uint> ClearQuestIds { get; init; } = Array.Empty<uint>();
        /// <summary>Raw item identifiers authored in the giveup-delete-item section.</summary>
        public IReadOnlyList<uint> GiveUpDeleteItemIds { get; init; } = Array.Empty<uint>();
        public IReadOnlyList<ushort> ProfessionSkillIds { get; init; } = Array.Empty<ushort>();
        public PvfExpertDisjointRules? DisjointRules { get; init; }
        public RepairRow? RepairAt(int level) => level > 0 && level <= RepairRows.Count ? RepairRows[level - 1] : null;

        // Fixed client RVA 0x082dae20..0x082dae5e subtracts the truncated remaining-value
        // fraction, rather than truncating the missing-value fraction.
        public uint RepairPrice(int level, int current)
        {
            RepairRow row = RepairAt(level) ?? throw new InvalidDataException("Missing PVF expert repair level");
            if (current < 0 || current > row.Maximum) throw new InvalidDataException("Expert endurance outside PVF range");
            return checked(row.FullCost - (uint)((ulong)row.FullCost * (uint)current / (uint)row.Maximum));
        }
    }

    private readonly IReadOnlyDictionary<ExpertJobCn115, Definition> definitions;
    public IReadOnlyDictionary<ExpertJobCn115, Definition> Definitions => definitions;
    public Definition? Find(ExpertJobCn115 job) => definitions.TryGetValue(job, out Definition? value) ? value : null;
    public PvfExpertJobCatalog(PvfContentSource source) : this(source.Read) { }

    public PvfExpertJobCatalog(Func<string, IReadOnlyList<PvfToken>> read)
    {
        IReadOnlyList<PvfToken> index = read("list/expertjob.lst");
        if (index.Count == 0 || index.Count % 2 != 0) throw new InvalidDataException("Invalid expert-job index");
        var parsed = new Dictionary<ExpertJobCn115, Definition>();
        for (int i = 0; i < index.Count; i += 2)
        {
            if (index[i].Kind != 0 || index[i].Bits is < 1 or > 4 || index[i + 1].Kind != 6)
                throw new InvalidDataException("Invalid expert-job index entry");
            var job = (ExpertJobCn115)index[i].Bits;
            string path = (index[i + 1].Text ?? "").Replace('\\', '/').ToLowerInvariant();
            if (!path.StartsWith("character/expertjob/", StringComparison.Ordinal) || !path.EndsWith(".exj", StringComparison.Ordinal)
                || path.Contains("..", StringComparison.Ordinal)) throw new InvalidDataException("Invalid expert-job source path");
            var tokens = read(path);
            int[] repair = Integers(tokens, "[endurance repair cost]");
            int[] initial = Integers(tokens, "[endurance initial value]");
            int[] reduction = Integers(tokens, "[endurance reduce]");
            int[] charge = Integers(tokens, "[limit store charge]");
            uint[] giveup = Integers(tokens, "[giveup cost]").Select(value => checked((uint)value)).ToArray();
            int[] skillEntries = Integers(tokens, "[skill]");
            if (skillEntries.Length % 2 != 0 || skillEntries.Where((value, index) => index % 2 == 0).Any(value => value is <= 0 or > ushort.MaxValue))
                throw new InvalidDataException("Invalid expert profession skill table");
            ushort[] professionSkills = skillEntries.Where((value, index) => index % 2 == 0).Select(value => checked((ushort)value)).ToArray();
            var rows = new List<RepairRow>();
            bool machine = Cn115ExpertStores.HasMachine(job);
            int[] upgrade = Integers(tokens, "[upgrade cost]");
            if (upgrade.Length % 2 != 0 || upgrade.Length > 510 || (upgrade.Length != 0 && !machine))
                throw new InvalidDataException("Invalid expert machine upgrade table");
            var upgradeCosts = new List<uint>();
            for (int u = 0; u < upgrade.Length; u += 2)
            {
                if (upgrade[u] != u / 2 + 1 || upgrade[u + 1] < 0)
                    throw new InvalidDataException("Invalid expert machine upgrade row");
                upgradeCosts.Add(checked((uint)upgrade[u + 1]));
            }

            if (machine)
            {
                if (repair.Length == 0 || repair.Length % 2 != 0 || initial.Length != 1 || initial[0] <= 0
                    || reduction.Length == 0 || reduction.Any(v => v <= 0)) throw new InvalidDataException("Missing expert machine rules");
                for (int r = 0; r < repair.Length; r += 2)
                {
                    if (repair[r] <= 0 || repair[r + 1] <= 0 || (long)repair[r] * repair[r + 1] > int.MaxValue)
                        throw new InvalidDataException("Invalid expert repair row");
                    rows.Add(new RepairRow((uint)repair[r], repair[r + 1]));
                }
                if (initial[0] > rows[0].Maximum) throw new InvalidDataException("Initial expert endurance exceeds maximum");
                if (charge.Length != 1 || charge[0] < 0) throw new InvalidDataException("Missing expert store charge ceiling");
            }
            else if (repair.Length != 0 || initial.Length != 0 || reduction.Length != 0)
                throw new InvalidDataException("Unexpected machine rules for non-machine expert job");
            if (upgradeCosts.Count > rows.Count)
                throw new InvalidDataException("Expert upgrade level exceeds repair rules");
            int[] items = Integers(tokens, "[items]");
            if (items.Length % 4 != 0) throw new InvalidDataException("Invalid expert recipe rows");
            var recipes = new List<Recipe>();
            for (int r = 0; r < items.Length; r += 4)
            {
                if (items[r] < 0 || items[r + 1] <= 0 || items[r + 2] <= 0 || items[r + 3] is < 1 or > 255)
                    throw new InvalidDataException("Invalid expert recipe entry");
                recipes.Add(new Recipe(items[r], (uint)items[r + 1], (uint)items[r + 2], (byte)items[r + 3]));
            }
            if (recipes.Select(v => v.Slot).Distinct().Count() != recipes.Count
                || !parsed.TryAdd(job, new Definition(job, path, machine ? initial[0] : 0, reduction, rows, recipes)
                    { StoreChargeLimit = machine ? checked((uint)charge[0]) : 0, GiveUpCosts = giveup, UpgradeCosts = upgradeCosts, ProfessionSkillIds = professionSkills,
                        ClearQuestIds = Integers(tokens, "[clear quests]").Select(value => checked((uint)value)).ToArray(),
                        GiveUpDeleteItemIds = Integers(tokens, "[giveup delete item]").Select(value => checked((uint)value)).ToArray(),
                        DisjointRules = job == ExpertJobCn115.Extraction ? new PvfExpertDisjointRules(tokens) : null }))
                throw new InvalidDataException("Repeated expert job or recipe slot");
        }
        definitions = parsed;
    }

    // Some authored EXJ files repeat the same root table. Accept equal repeats only.
    private static int[] Integers(IReadOnlyList<PvfToken> tokens, string tag)
    {
        int[]? found = null;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Kind != 3 || tokens[i].Text != tag) continue;
            var values = new List<int>();
            while (i + 1 < tokens.Count && tokens[i + 1].Kind != 3)
            {
                PvfToken token = tokens[++i];
                if (token.Kind != 0) throw new InvalidDataException("Non-integer expert rule " + tag);
                values.Add(token.Bits);
            }
            int[] next = values.ToArray();
            if (found != null && !found.SequenceEqual(next)) throw new InvalidDataException("Conflicting expert rule " + tag);
            found = next;
        }
        return found ?? Array.Empty<int>();
    }
}
