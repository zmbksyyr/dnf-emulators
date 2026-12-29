#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfSymbolEmblemResonanceCatalog
{
	public sealed record LevelRule(int Weight, int SuccessRateBasisPoints, uint Cost);

	public sealed record SymbolStep(byte Type, byte Grade, byte Level, uint CumulativeFame);

	public sealed record FailRewardRule(uint ItemId, uint Count);

	public const string ResonancePath = "live/else/chn/common/emblemremodel/symbolemblemsystem/symbolemblemresonancesystem.ctp";

	public const string SymbolPath = "live/else/chn/common/emblemremodel/symbolemblemsystem/symbolemblemsystem.ctp";

	public const string DefaultMailSender = "达芙妮·马弗罗";

	private readonly Dictionary<(byte Grade, byte Level), LevelRule> _rules;

	private readonly Dictionary<byte, SymbolStep[]> _stepsByType;

	public string RulesHash { get; }

	public uint CostItemId { get; }

	public uint MultiColorCost { get; }

	public int MultiColorAppearanceRate { get; }

	public int DuplicateButtonBonusRate { get; }

	public FailRewardRule FailReward { get; }

	public IReadOnlyList<int> ComboRates { get; }

	public IReadOnlyDictionary<(byte Grade, byte Level), LevelRule> Rules => _rules;

	public IReadOnlyDictionary<byte, SymbolStep[]> StepsByType => _stepsByType;

	public PvfSymbolEmblemResonanceCatalog(PvfContentSource source)
		: this(source.ReadCompiledTable(ResonancePath), source.ReadCompiledTable(SymbolPath))
	{
	}

	public PvfSymbolEmblemResonanceCatalog(PvfCompiledTable resonanceTable, PvfCompiledTable symbolTable)
	{
		ArgumentNullException.ThrowIfNull(resonanceTable);
		ArgumentNullException.ThrowIfNull(symbolTable);

		RulesHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{resonanceTable.Sha256}:{symbolTable.Sha256}"))).ToLowerInvariant();

		Dictionary<(byte Grade, byte Level), int> weights = ReadGradeLevelMap(resonanceTable, "[resonance button weight]", "[weight]");
		Dictionary<(byte Grade, byte Level), int> rates = ReadGradeLevelMap(resonanceTable, "[resonance success rate]", "[rate]");
		Dictionary<(byte Grade, byte Level), int> costs = ReadGradeLevelMap(resonanceTable, "[resonance cost]", "[cost]");

		if (weights.Count == 0
			|| !weights.Keys.ToHashSet().SetEquals(rates.Keys)
			|| !weights.Keys.ToHashSet().SetEquals(costs.Keys))
		{
			throw Bad("Resonance weight/rate/cost tables are missing or mismatched");
		}

		_rules = new Dictionary<(byte, byte), LevelRule>(weights.Count);
		foreach (KeyValuePair<(byte Grade, byte Level), int> entry in weights)
		{
			int weight = entry.Value;
			int rate = rates[entry.Key];
			int cost = costs[entry.Key];
			if (weight < 0 || weight > 10000 || rate < 0 || rate > 10000 || cost < 1)
			{
				throw Bad($"Invalid resonance rule for grade={entry.Key.Grade} level={entry.Key.Level}");
			}
			_rules[entry.Key] = new LevelRule(weight, rate, checked((uint)cost));
		}

		long costItem = ScalarRootInteger(resonanceTable, "[cost item index]");
		long multiCost = ScalarRootInteger(resonanceTable, "[multi color cost]");
		long dupBonus = ScalarRootInteger(resonanceTable, "[duplicate button bonus rate]");
		long multiRate = ScalarRootInteger(resonanceTable, "[multi color appearance rate]");
		long[] failCells = RootCellsIntegers(resonanceTable, "[fail reward]");

		if (failCells.Length != 2
			|| failCells[0] <= 0 || failCells[0] > uint.MaxValue
			|| failCells[1] <= 0 || failCells[1] > uint.MaxValue
			|| costItem <= 0 || costItem > uint.MaxValue
			|| multiCost <= 0 || multiCost > uint.MaxValue
			|| dupBonus < 0 || dupBonus > int.MaxValue
			|| multiRate < 0 || multiRate > 10000)
		{
			throw Bad("Invalid scalar resonance parameters");
		}

		CostItemId = checked((uint)costItem);
		MultiColorCost = checked((uint)multiCost);
		DuplicateButtonBonusRate = checked((int)dupBonus);
		MultiColorAppearanceRate = checked((int)multiRate);
		FailReward = new FailRewardRule(checked((uint)failCells[0]), checked((uint)failCells[1]));

		PvfCompiledRecord comboRoot = OnlyRoot(resonanceTable, "[resonance combo rate]");
		(int Step, int Rate)[] comboRows = Children(resonanceTable, comboRoot, "[option]")
			.Select(opt => (Step: checked((int)OneInteger(resonanceTable, opt, "[step]")), Rate: checked((int)OneInteger(resonanceTable, opt, "[rate]"))))
			.OrderBy(x => x.Step)
			.ToArray();
		if (comboRows.Length == 0
			|| !comboRows.Select(x => x.Step).SequenceEqual(Enumerable.Range(1, comboRows.Length))
			|| comboRows.Any(x => x.Rate < 0 || x.Rate > 10000))
		{
			throw Bad("Invalid resonance combo rate table");
		}
		ComboRates = comboRows.Select(x => x.Rate).ToArray();

		Dictionary<byte, List<SymbolStep>> grouped = new Dictionary<byte, List<SymbolStep>>();
		foreach (PvfCompiledRecord root in Roots(symbolTable, "[symbol option]"))
		{
			long typeLong = OneInteger(symbolTable, root, "[type]");
			long gradeLong = OneInteger(symbolTable, root, "[grade]");
			long startFameLong = OneInteger(symbolTable, root, "[start fame]");
			if (typeLong < 0 || typeLong >= SymbolEmblemResonanceCn115.SymbolCount || gradeLong < 0 || gradeLong > byte.MaxValue || startFameLong < 0 || startFameLong > uint.MaxValue)
			{
				throw Bad("Invalid symbol option header");
			}
			PvfCompiledCell[] levelCells = OnlyChild(symbolTable, root, "[level stat]").Cells;
			if (levelCells.Length == 0 || levelCells.Length % 3 != 0)
			{
				throw Bad("Invalid symbol option [level stat] table");
			}
			byte type = (byte)typeLong;
			byte grade = (byte)gradeLong;
			uint cumulativeFame = checked((uint)startFameLong);
			if (!grouped.TryGetValue(type, out List<SymbolStep>? list))
			{
				list = new List<SymbolStep>();
				grouped[type] = list;
			}
			foreach (PvfCompiledCell[] chunk in levelCells.Chunk(3))
			{
				long levelLong = Integer(chunk[0]);
				long statId = Integer(chunk[1]);
				long addFame = Integer(chunk[2]);
				if (levelLong < 1 || levelLong > byte.MaxValue || statId < 1 || addFame < 0 || addFame > uint.MaxValue)
				{
					throw Bad("Invalid symbol level stat entry");
				}
				cumulativeFame = checked(cumulativeFame + (uint)addFame);
				list.Add(new SymbolStep(type, grade, (byte)levelLong, cumulativeFame));
			}
		}

		_stepsByType = new Dictionary<byte, SymbolStep[]>(SymbolEmblemResonanceCn115.SymbolCount);
		ValidateAndInstallSteps(grouped);
	}

	public PvfSymbolEmblemResonanceCatalog(
		string rulesHash,
		uint costItemId,
		uint multiColorCost,
		int multiColorAppearanceRate,
		int duplicateButtonBonusRate,
		FailRewardRule failReward,
		IReadOnlyList<int> comboRates,
		IReadOnlyDictionary<(byte Grade, byte Level), LevelRule> rules,
		IReadOnlyDictionary<byte, SymbolStep[]> stepsByType)
	{
		if (string.IsNullOrEmpty(rulesHash) || rulesHash.Length != 64)
		{
			throw Bad("RulesHash must be 64 characters");
		}
		if (costItemId == 0 || multiColorCost == 0 || multiColorAppearanceRate < 0 || multiColorAppearanceRate > 10000
			|| duplicateButtonBonusRate < 0 || failReward.ItemId == 0 || failReward.Count == 0
			|| comboRates.Count == 0 || comboRates.Any(r => r < 0 || r > 10000) || rules.Count == 0)
		{
			throw Bad("Invalid synthetic resonance catalog parameters");
		}
		RulesHash = rulesHash;
		CostItemId = costItemId;
		MultiColorCost = multiColorCost;
		MultiColorAppearanceRate = multiColorAppearanceRate;
		DuplicateButtonBonusRate = duplicateButtonBonusRate;
		FailReward = failReward;
		ComboRates = comboRates.ToArray();
		_rules = new Dictionary<(byte, byte), LevelRule>(rules);
		_stepsByType = new Dictionary<byte, SymbolStep[]>(SymbolEmblemResonanceCn115.SymbolCount);
		ValidateAndInstallSteps(stepsByType.ToDictionary(kv => kv.Key, kv => kv.Value.ToList()));
	}

	public static PvfSymbolEmblemResonanceCatalog CreateDefault(
		string? rulesHash = null,
		int? multiColorAppearanceRate = null,
		int? duplicateButtonBonusRate = null,
		int[]? comboRates = null)
	{
		Dictionary<(byte Grade, byte Level), LevelRule> rules = new Dictionary<(byte, byte), LevelRule>
		{
			[(0, 1)] = new(6500, 10000, 50),
			[(0, 2)] = new(5600, 9500, 55),
			[(0, 3)] = new(4900, 9000, 65),
			[(0, 4)] = new(4200, 8500, 75),
			[(0, 5)] = new(3600, 8000, 90),
			[(1, 1)] = new(3000, 7200, 110),
			[(1, 2)] = new(2500, 6400, 130),
			[(1, 3)] = new(2000, 5600, 150),
			[(1, 4)] = new(1600, 4800, 175),
			[(1, 5)] = new(1200, 4000, 200),
			[(2, 1)] = new(900, 2500, 220),
			[(2, 2)] = new(600, 2200, 240),
			[(2, 3)] = new(400, 1800, 260),
			[(2, 4)] = new(200, 1500, 280),
			[(2, 5)] = new(100, 1200, 300),
		};

		(byte Grade, byte Level, uint Fame)[] ladder =
		[
			(0, 1, 12), (0, 2, 24), (0, 3, 36), (0, 4, 48), (0, 5, 60),
			(1, 1, 78), (1, 2, 96), (1, 3, 114), (1, 4, 132), (1, 5, 150),
			(2, 1, 175), (2, 2, 200), (2, 3, 225), (2, 4, 250), (2, 5, 275),
			(3, 1, 300),
		];
		Dictionary<byte, SymbolStep[]> steps = new Dictionary<byte, SymbolStep[]>(SymbolEmblemResonanceCn115.SymbolCount);
		for (byte t = 0; t < SymbolEmblemResonanceCn115.SymbolCount; t++)
		{
			steps[t] = ladder.Select(s => new SymbolStep(t, s.Grade, s.Level, s.Fame)).ToArray();
		}

		string hash = rulesHash ?? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("cn115-symbol-emblem-resonance-default-v1"))).ToLowerInvariant();
		return new PvfSymbolEmblemResonanceCatalog(
			hash,
			costItemId: 490718835u,
			multiColorCost: 300u,
			multiColorAppearanceRate: multiColorAppearanceRate ?? 100,
			duplicateButtonBonusRate: duplicateButtonBonusRate ?? 100,
			failReward: new FailRewardRule(490719431u, 1u),
			comboRates: comboRates ?? [3500, 3000, 2500, 2000],
			rules: rules,
			stepsByType: steps);
	}

	private void ValidateAndInstallSteps(Dictionary<byte, List<SymbolStep>> grouped)
	{
		if (grouped.Count != SymbolEmblemResonanceCn115.SymbolCount
			|| !Enumerable.Range(0, SymbolEmblemResonanceCn115.SymbolCount).All(t => grouped.ContainsKey((byte)t)))
		{
			throw Bad("Symbol option table must define types 0..4");
		}
		for (byte type = 0; type < SymbolEmblemResonanceCn115.SymbolCount; type++)
		{
			SymbolStep[] ordered = grouped[type]
				.OrderBy(s => s.Grade)
				.ThenBy(s => s.Level)
				.ToArray();
			if (ordered.Length < 2
				|| ordered.Select(s => (s.Grade, s.Level)).Distinct().Count() != ordered.Length)
			{
				throw Bad($"Duplicate or incomplete step ladder for symbol type {type}");
			}
			for (int i = 0; i < ordered.Length - 1; i++)
			{
				if (!_rules.ContainsKey((ordered[i].Grade, ordered[i].Level)))
				{
					throw Bad($"Missing resonance rule for type={type} grade={ordered[i].Grade} level={ordered[i].Level}");
				}
			}
			_stepsByType[type] = ordered;
		}
	}

	public byte[] DefaultSymbols()
	{
		byte[] symbols = new byte[SymbolEmblemResonanceCn115.SymbolsSize];
		for (byte type = 0; type < SymbolEmblemResonanceCn115.SymbolCount; type++)
		{
			SymbolStep first = _stepsByType[type][0];
			int offset = type * 3;
			symbols[offset] = type;
			symbols[offset + 1] = first.Grade;
			symbols[offset + 2] = first.Level;
		}
		return symbols;
	}

	public SymbolStep ResolveSlot(ReadOnlySpan<byte> symbols, byte type)
	{
		if (symbols.Length != SymbolEmblemResonanceCn115.SymbolsSize || type >= SymbolEmblemResonanceCn115.SymbolCount)
		{
			throw Bad("Invalid symbol resonance state vector");
		}
		int offset = type * 3;
		if (symbols[offset] != type)
		{
			throw Bad($"Symbol header mismatch at slot {type}");
		}
		byte grade = symbols[offset + 1];
		byte level = symbols[offset + 2];
		SymbolStep[] steps = _stepsByType[type];
		for (int i = 0; i < steps.Length; i++)
		{
			if (steps[i].Grade == grade && steps[i].Level == level)
			{
				return steps[i];
			}
		}
		throw Bad($"Unknown symbol step type={type} grade={grade} level={level}");
	}

	public bool IsMax(ReadOnlySpan<byte> symbols, byte type)
	{
		SymbolStep current = ResolveSlot(symbols, type);
		SymbolStep[] steps = _stepsByType[type];
		return current == steps[^1];
	}

	public bool AllBaseMaxed(ReadOnlySpan<byte> symbols)
	{
		for (byte type = 0; type < SymbolEmblemResonanceCn115.BaseSymbolCount; type++)
		{
			if (!IsMax(symbols, type))
			{
				return false;
			}
		}
		return true;
	}

	public LevelRule RuleForBase(ReadOnlySpan<byte> symbols, byte type)
	{
		if (type >= SymbolEmblemResonanceCn115.BaseSymbolCount)
		{
			throw Bad("Base symbol rule requires type 0..3");
		}
		SymbolStep current = ResolveSlot(symbols, type);
		if (!_rules.TryGetValue((current.Grade, current.Level), out LevelRule? rule))
		{
			throw Bad($"Symbol type={type} is already maxed");
		}
		return rule;
	}

	public LevelRule RuleForMultiColor(ReadOnlySpan<byte> symbols)
	{
		SymbolStep? highest = null;
		for (byte type = 0; type < SymbolEmblemResonanceCn115.BaseSymbolCount; type++)
		{
			if (IsMax(symbols, type))
			{
				continue;
			}
			SymbolStep step = ResolveSlot(symbols, type);
			if (highest == null
				|| step.Grade > highest.Grade
				|| (step.Grade == highest.Grade && step.Level > highest.Level))
			{
				highest = step;
			}
		}
		if (highest == null || !_rules.TryGetValue((highest.Grade, highest.Level), out LevelRule? rule))
		{
			throw Bad("All base symbols are already maxed");
		}
		return rule;
	}

	public void AdvanceBaseOneStep(byte[] symbols, byte type)
	{
		if (type >= SymbolEmblemResonanceCn115.BaseSymbolCount)
		{
			throw Bad("Can only advance base symbol types 0..3");
		}
		SymbolStep current = ResolveSlot(symbols, type);
		SymbolStep[] steps = _stepsByType[type];
		int index = Array.IndexOf(steps, current);
		if (index < 0)
		{
			throw Bad("Symbol step not found");
		}
		if (index + 1 < steps.Length)
		{
			SymbolStep next = steps[index + 1];
			symbols[type * 3 + 1] = next.Grade;
			symbols[type * 3 + 2] = next.Level;
		}
	}

	public byte[] SyncMultiColor(byte[] symbols)
	{
		SymbolStep min = ResolveSlot(symbols, 0);
		for (byte type = 1; type < SymbolEmblemResonanceCn115.BaseSymbolCount; type++)
		{
			SymbolStep candidate = ResolveSlot(symbols, type);
			int cmp = candidate.Grade - min.Grade;
			if (cmp == 0)
			{
				cmp = candidate.Level - min.Level;
			}
			if (cmp < 0)
			{
				min = candidate;
			}
		}
		symbols[12] = SymbolEmblemResonanceCn115.MultiColorSymbolType;
		symbols[13] = min.Grade;
		symbols[14] = min.Level;
		ResolveSlot(symbols, SymbolEmblemResonanceCn115.MultiColorSymbolType);
		return symbols;
	}

	public uint TotalFame(ReadOnlySpan<byte> symbols)
	{
		ulong total = 0;
		for (byte type = 0; type < SymbolEmblemResonanceCn115.SymbolCount; type++)
		{
			total += ResolveSlot(symbols, type).CumulativeFame;
		}
		return checked((uint)total);
	}

	private static Dictionary<(byte Grade, byte Level), int> ReadGradeLevelMap(PvfCompiledTable table, string rootName, string valueTag)
	{
		PvfCompiledRecord root = OnlyRoot(table, rootName);
		Dictionary<(byte, byte), int> result = new Dictionary<(byte, byte), int>();
		foreach (PvfCompiledRecord option in Children(table, root, "[option]"))
		{
			long grade = OneInteger(table, option, "[grade]");
			long level = OneInteger(table, option, "[level]");
			long value = OneInteger(table, option, valueTag);
			if (grade < 0 || grade > byte.MaxValue || level < 1 || level > byte.MaxValue || value < int.MinValue || value > int.MaxValue)
			{
				throw Bad($"Invalid {rootName} entry");
			}
			if (!result.TryAdd(((byte)grade, (byte)level), (int)value))
			{
				throw Bad($"Duplicate {rootName} key ({grade},{level})");
			}
		}
		return result;
	}

	private static IEnumerable<PvfCompiledRecord> Roots(PvfCompiledTable table, string name)
	{
		return table.Named(name).Where(r => r.Parent == -1);
	}

	private static PvfCompiledRecord OnlyRoot(PvfCompiledTable table, string name)
	{
		PvfCompiledRecord[] roots = Roots(table, name).ToArray();
		if (roots.Length != 1)
		{
			throw Bad("Missing or duplicate root " + name);
		}
		return roots[0];
	}

	private static IEnumerable<PvfCompiledRecord> Children(PvfCompiledTable table, PvfCompiledRecord parent, string name)
	{
		foreach (PvfCompiledReference reference in parent.References.Where(r => r.Name == name))
		{
			foreach (ulong index in reference.Records)
			{
				PvfCompiledRecord child = table.Records[index];
				if (child.Parent != parent.Index || child.Name != name)
				{
					throw Bad("Broken child ownership for " + name);
				}
				yield return child;
			}
		}
	}

	private static PvfCompiledRecord OnlyChild(PvfCompiledTable table, PvfCompiledRecord parent, string name)
	{
		PvfCompiledRecord[] children = Children(table, parent, name).ToArray();
		if (children.Length != 1)
		{
			throw Bad("Missing or duplicate child " + name);
		}
		return children[0];
	}

	private static long OneInteger(PvfCompiledTable table, PvfCompiledRecord parent, string name)
	{
		PvfCompiledCell[] cells = OnlyChild(table, parent, name).Cells;
		if (cells.Length != 1)
		{
			throw Bad("Expected single integer cell for " + name);
		}
		return Integer(cells[0]);
	}

	private static long ScalarRootInteger(PvfCompiledTable table, string name)
	{
		PvfCompiledCell[] cells = OnlyRoot(table, name).Cells;
		if (cells.Length != 1)
		{
			throw Bad("Expected single integer cell for root " + name);
		}
		return Integer(cells[0]);
	}

	private static long[] RootCellsIntegers(PvfCompiledTable table, string name)
	{
		return OnlyRoot(table, name).Cells.Select(Integer).ToArray();
	}

	private static long Integer(PvfCompiledCell cell)
	{
		if (cell.Number is double number
			&& number == Math.Truncate(number)
			&& number >= int.MinValue
			&& number <= uint.MaxValue)
		{
			return checked((long)number);
		}
		throw Bad("Expected exact integer cell");
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("CN symbol emblem resonance: " + reason);
	}
}
