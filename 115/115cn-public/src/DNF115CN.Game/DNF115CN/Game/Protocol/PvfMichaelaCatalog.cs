using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public enum MichaelaMode
{
	Normal = 0,
	Hard = 1,
	Single = 2,
	Match = 3,
}

public sealed class PvfMichaelaCatalog
{
	public sealed record Rule(PvfCompiledRecord Trigger, PvfCompiledRecord Behavior, PvfCompiledRecord[] Conditions, PvfCompiledRecord[] Actions);

	public const byte RaidId = 15;

	public const string Root = "contents/2026/fallensaintmichaela/etc/";

	public const string NormalPath = "contents/2026/fallensaintmichaela/etc/michaelaraid.normal.ctp";

	public const string ObjectsPath = "contents/2026/fallensaintmichaela/etc/michaelaraid.normal.object.ctp";

	public const string HardPath = "contents/2026/fallensaintmichaela/etc/michaelaraid.hard.ctp";

	public const string HardObjectsPath = "contents/2026/fallensaintmichaela/etc/michaelaraid.hard.object.ctp";

	public const string MatchPath = "contents/2026/fallensaintmichaela/etc/michaelaraid.match.ctp";

	public const string MatchObjectsPath = "contents/2026/fallensaintmichaela/etc/michaelaraid.match.object.ctp";

	public const string SinglePath = "contents/2026/fallensaintmichaela/etc/michaelaraid.single.ctp";

	public const string SingleObjectsPath = "contents/2026/fallensaintmichaela/etc/michaelaraid.single.object.ctp";

	public static MichaelaMode ResolveMode(ReadOnlySpan<byte> options)
	{
		if (options.Length < 6)
			return MichaelaMode.Normal;
		// Verified against Transparent 1.1.0 sub_140f2efa0: NativeOptions[4] selects 0=Normal, 1=Hard, 2=Single, 3=Match.
		return options[4] switch
		{
			1 => MichaelaMode.Hard,
			2 => MichaelaMode.Single,
			3 => MichaelaMode.Match,
			_ => options[1] == 1 ? MichaelaMode.Hard : (Cn110SoloRaidRecruitmentR1726.IsDedicatedSoloOptions(options) ? MichaelaMode.Single : MichaelaMode.Normal),
		};
	}

	public static string RewardDifficulty(MichaelaMode mode) => mode switch
	{
		MichaelaMode.Single => "single",
		MichaelaMode.Match => "match",
		MichaelaMode.Hard => "hard",
		_ => "normal",
	};

	public const string SymbolsPath = "contents/2026/fallensaintmichaela/etc/michaelaraid.symbol.ctp";

	public const string TimersPath = "contents/2026/fallensaintmichaela/etc/michaelaraid.timer.ctp";

	public const string RewardsPath = "contents/2026/fallensaintmichaela/etc/michaelaraidreward.ctp";

	public PvfCompiledTable Normal { get; }

	public PvfCompiledTable Objects { get; }

	public PvfCompiledTable Symbols { get; }

	public PvfCompiledTable Timers { get; }

	public PvfCompiledTable Rewards { get; }

	public string Fingerprint { get; }

	public int LogicalPhaseCount { get; }

	public int MaximumMembers { get; }

	public int MinimumMembers { get; }

	public int MaximumParties { get; }

	public int DisconnectWaitSeconds { get; }

	public int StartDelaySeconds { get; }

	public int WeeklyClearCount { get; }

	public int WeeklyRewardCount { get; }

	public int HomeDungeon { get; }

	public int FieldDungeon { get; }

	public int MinimumDungeonClears { get; }

	public int CoinLimit { get; }

	public IReadOnlyList<int> RevivalSeconds { get; }

	public IReadOnlyDictionary<string, int> SymbolIds { get; }

	public IReadOnlyList<Rule> Rules { get; }

	public Rule ClearRule { get; }

	public Rule FailRule { get; }

	public PvfMichaelaCatalog(Func<string, PvfCompiledTable> read)
	{
		ArgumentNullException.ThrowIfNull(read, "read");
		Normal = Owned(read, "contents/2026/fallensaintmichaela/etc/michaelaraid.normal.ctp");
		Objects = Owned(read, "contents/2026/fallensaintmichaela/etc/michaelaraid.normal.object.ctp");
		Symbols = Owned(read, "contents/2026/fallensaintmichaela/etc/michaelaraid.symbol.ctp");
		Timers = Owned(read, "contents/2026/fallensaintmichaela/etc/michaelaraid.timer.ctp");
		Rewards = Owned(read, "contents/2026/fallensaintmichaela/etc/michaelaraidreward.ctp");
		LogicalPhaseCount = Positive(Scalar(Normal, -1, "[PHASE MAX]"));
		PvfCompiledRecord[] array = Children(Normal, -1, "[PHASE]");
		if (array.Length != LogicalPhaseCount)
		{
			throw Bad("Phase block count does not match PHASE MAX");
		}
		if (array.Length != 1)
		{
			throw Bad("Unverified multi-block Michaela dialect");
		}
		int phase = array[0].Index;
		MaximumMembers = Positive(Scalar(Normal, -1, "[RAID MEMBER MAX]"));
		MinimumMembers = Positive(Scalar(Normal, -1, "[RAID START MINIMUM MEMBER]"));
		MaximumParties = Positive(Scalar(Normal, -1, "[RAID PARTY MAX]"));
		if (MinimumMembers > MaximumMembers)
		{
			throw Bad("Minimum roster exceeds maximum");
		}
		DisconnectWaitSeconds = Positive(Scalar(Normal, -1, "[DISCONN MEMBER WAIT TIME]"));
		StartDelaySeconds = NonNegative(Scalar(Normal, -1, "[START DELAY TIME]"));
		WeeklyClearCount = NonNegative(Scalar(Normal, -1, "[WEEKLY CLEAR COUNT]"));
		WeeklyRewardCount = NonNegative(Scalar(Normal, -1, "[WEEKLY REWARD COUNT]"));
		HomeDungeon = Positive(Scalar(Normal, -1, "[HOME DUNGEON INDEX]"));
		FieldDungeon = Positive(Scalar(Normal, -1, "[FIELD DUNGEON INDEX]"));
		MinimumDungeonClears = NonNegative(Scalar(Normal, phase, "[MINIMAL DUNGEON CLEAR COUNT]"));
		CoinLimit = NonNegative(Scalar(Normal, phase, "[PHASE COIN LIMIT]"));
		int[] array2 = Child(Normal, -1, "[REVIVAL TIME]").Cells.Select(Integer).ToArray();
		if (array2.Length == 0 || array2.Any((int n) => n < 0))
		{
			throw Bad("Invalid revival schedule");
		}
		RevivalSeconds = Array.AsReadOnly(array2);
		PvfCompiledCell[] cells = Child(Symbols, -1, "[SYMBOL]").Cells;
		if (cells.Length % 2 != 0)
		{
			throw Bad("Truncated symbol pairs");
		}
		Dictionary<string, int> dictionary = new Dictionary<string, int>(StringComparer.Ordinal);
		foreach (PvfCompiledCell[] item in cells.Chunk(2))
		{
			if (!dictionary.TryAdd(Text(item[1]), NonNegative(Integer(item[0]))))
			{
				throw Bad("Duplicate symbol name");
			}
		}
		if (dictionary.Values.Distinct().Count() != dictionary.Count)
		{
			throw Bad("Duplicate symbol ID");
		}
		SymbolIds = dictionary.AsReadOnly();
		PvfCompiledRecord[] array3 = Normal.Records.Where((PvfCompiledRecord r) =>
		{
			bool flag = r.Parent == phase;
			if (flag)
			{
				string name = r.Name;
				bool flag2 = ((name == "[TRIGGER]" || name == "[BEHAVIOR]") ? true : false);
				flag = flag2;
			}
			return flag;
		}).ToArray();
		if (array3.Length % 2 != 0)
		{
			throw Bad("Unpaired trigger/behavior");
		}
		List<Rule> list = new List<Rule>();
		foreach (PvfCompiledRecord[] item2 in array3.Chunk(2))
		{
			if (item2[0].Name != "[TRIGGER]" || item2[1].Name != "[BEHAVIOR]")
			{
				throw Bad("Wrong trigger/behavior order");
			}
			list.Add(new Rule(item2[0], item2[1], Children(Normal, item2[0].Index), Children(Normal, item2[1].Index)));
		}
		Rules = list.AsReadOnly();
		ClearRule = Terminal("[CLEAR PHASE]");
		FailRule = Terminal("[FAIL PHASE]");
		ValidateTerminal(ClearRule);
		ValidateTerminal(FailRule);
		Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", new PvfCompiledTable[5] { Normal, Objects, Symbols, Timers, Rewards }.Select((PvfCompiledTable t) => t.Path + ":" + t.Sha256.ToLowerInvariant()))))).ToLowerInvariant();
	}

	public bool IsClear(IReadOnlyDictionary<string, int> symbols, IReadOnlyDictionary<string, string> objects, string? changedSymbol)
	{
		return Matches(ClearRule, symbols, objects, changedSymbol);
	}

	public bool IsFailed(IReadOnlyDictionary<string, int> symbols, IReadOnlyDictionary<string, string> objects, string? changedSymbol)
	{
		return Matches(FailRule, symbols, objects, changedSymbol);
	}

	private Rule Terminal(string name)
	{
		Rule[] array = Rules.Where((Rule r) => r.Actions.Any((PvfCompiledRecord a) => a.Name == name)).ToArray();
		if (array != null && array.Length == 1)
		{
			Rule rule = array[0];
			if (rule.Actions.Length == 1)
			{
				return rule;
			}
		}
		throw Bad("Ambiguous terminal rule " + name);
	}

	private static void ValidateTerminal(Rule rule)
	{
		if (rule.Conditions.Length == 0)
		{
			throw Bad("Unconditional terminal behavior");
		}
		PvfCompiledRecord[] conditions = rule.Conditions;
		foreach (PvfCompiledRecord pvfCompiledRecord in conditions)
		{
			if (pvfCompiledRecord.Name == "[ON CHANGE SYMBOL]")
			{
				PvfCompiledCell[] cells = pvfCompiledRecord.Cells;
				if (cells != null && cells.Length == 1)
				{
					PvfCompiledCell cell = cells[0];
					Text(cell);
					continue;
				}
			}
			string name = pvfCompiledRecord.Name;
			bool flag = ((name == "[IF]" || name == "[IF OBJECT STATE]") ? true : false);
			if (!flag || pvfCompiledRecord.Cells.Length != 3)
			{
				throw Bad("Unverified terminal condition");
			}
			Text(pvfCompiledRecord.Cells[0]);
			switch (Text(pvfCompiledRecord.Cells[1]))
			{
			case "[==]":
			case "[!=]":
			case "[<]":
			case "[<=]":
			case "[>]":
			case "[>=]":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (!flag)
			{
				throw Bad("Unverified comparison");
			}
			if (pvfCompiledRecord.Name == "[IF]")
			{
				Integer(pvfCompiledRecord.Cells[2]);
				continue;
			}
			name = Text(pvfCompiledRecord.Cells[1]);
			if ((!(name == "[==]") && !(name == "[!=]")) || 1 == 0)
			{
				throw Bad("Unverified object ordering");
			}
			Text(pvfCompiledRecord.Cells[2]);
		}
	}

	private static bool Matches(Rule rule, IReadOnlyDictionary<string, int> symbols, IReadOnlyDictionary<string, string> objects, string? changed)
	{
		PvfCompiledRecord[] conditions = rule.Conditions;
		foreach (PvfCompiledRecord pvfCompiledRecord in conditions)
		{
			string text = Text(pvfCompiledRecord.Cells[0]);
			if (pvfCompiledRecord.Name == "[ON CHANGE SYMBOL]")
			{
				if (changed != text)
				{
					return false;
				}
				continue;
			}
			string text2 = Text(pvfCompiledRecord.Cells[1]);
			if (pvfCompiledRecord.Name == "[IF OBJECT STATE]")
			{
				if (!objects.TryGetValue(text, out string value))
				{
					return false;
				}
				bool flag = value == Text(pvfCompiledRecord.Cells[2]);
				if (!((text2 == "[==]") ? flag : (!flag)))
				{
					return false;
				}
			}
			else
			{
				if (!symbols.TryGetValue(text, out var value2))
				{
					return false;
				}
				int num = Integer(pvfCompiledRecord.Cells[2]);
				if (!(text2 switch
				{
					"[==]" => value2 == num, 
					"[!=]" => value2 != num, 
					"[<]" => value2 < num, 
					"[<=]" => value2 <= num, 
					"[>]" => value2 > num, 
					"[>=]" => value2 >= num, 
					_ => false, 
				}))
				{
					return false;
				}
			}
		}
		return true;
	}

	public static Cn115RaidDirectory.Limits Recruitment(Func<string, PvfCompiledTable> read, byte[] options)
    {
        if (options.Length != 6 || options[0] > 1 || options[1] > 1 || (options[0] == 1 && options[4] is not (2 or 3)))
            throw Bad("unsupported recruitment mode");
        // The normal CTP is the common header. Its mode selector explicitly puts
        // normal and hard on channel 121. The hard CTP contains only a phase override.
        var table = Owned(read, NormalPath);
        if (options[1] == 1)
        {
            var selector = Child(table, -1, "[RAID LIST WINDOW DIFFICULTY INFO]");
            bool listed = Children(table, selector.Index, "[INFO]").Any(row =>
                Scalar(table, row.Index, "[CHANNEL TYPE]") == 121 &&
                Child(table, row.Index, "[DIFFICULTY]").Cells.Any(cell => Text(cell) == "hard"));
            if (!listed) throw Bad("hard recruitment absent from shared mode selector");
            PvfCompiledTable hard;
            try { hard = Owned(read, HardPath); }
            catch (FileNotFoundException) { throw Bad("missing hard phase"); }
            if (Children(hard, -1) is not [{ Name: "[PHASE]" }])
                throw Bad("unverified hard recruitment overrides");
        }
        int members = Positive(Scalar(table, -1, "[RAID MEMBER MAX]"));
        int parties = Positive(Scalar(table, -1, "[RAID PARTY MAX]"));
        if (members > 64 || parties > 16 || members > 4 * parties)
            throw Bad("invalid recruitment capacity");
        return new(members, parties);
    }

    private static PvfCompiledTable Owned(Func<string, PvfCompiledTable> read, string path)
	{
		PvfCompiledTable table = read(path);
		if (table.Path != path || table.Sha256.Length != 64 || table.Sha256.Any((char c) => !Uri.IsHexDigit(c)) || table.Bytes < 36 || table.Header.Length != 9 || table.Header[0] != 1 || table.Header[1] != table.Records.Length || table.Records.Where((PvfCompiledRecord r, int i) => r.Index != i || r.Parent < -1 || r.Parent >= i).Any())
		{
			throw Bad("Incompatible table " + path);
		}
		PvfCompiledRecord[] records = table.Records;
		foreach (PvfCompiledRecord row in records)
		{
			PvfCompiledReference[] references = row.References;
			foreach (PvfCompiledReference reference in references)
			{
				if (reference.Records.Any((ulong i) => i >= (ulong)table.Records.Length || table.Records[i].Parent != row.Index || table.Records[i].Name != reference.Name))
				{
					throw Bad("CTP reference crosses its owner");
				}
			}
		}
		return table;
	}

	private static PvfCompiledRecord[] Children(PvfCompiledTable t, int parent, string? name = null)
	{
		return t.Records.Where((PvfCompiledRecord r) => r.Parent == parent && (name == null || r.Name == name)).ToArray();
	}

	private static PvfCompiledRecord Child(PvfCompiledTable t, int parent, string name)
	{
		PvfCompiledRecord[] array = Children(t, parent, name);
		if (array != null && array.Length == 1)
		{
			return array[0];
		}
		throw Bad("Missing or ambiguous owned field " + name);
	}

	private static int Scalar(PvfCompiledTable t, int parent, string name)
	{
		PvfCompiledCell[] cells = Child(t, parent, name).Cells;
		if (cells != null && cells.Length == 1)
		{
			PvfCompiledCell cell = cells[0];
			return Integer(cell);
		}
		throw Bad("Expected scalar " + name);
	}

	private static int Integer(PvfCompiledCell cell)
	{
		uint tag = cell.Tag;
		if (tag - 4 <= 1)
		{
			double? number = cell.Number;
			if (number.HasValue)
			{
				double valueOrDefault = number.GetValueOrDefault();
				if (double.IsFinite(valueOrDefault) && valueOrDefault == Math.Truncate(valueOrDefault) && valueOrDefault >= -2147483648.0 && valueOrDefault <= 2147483647.0)
				{
					return (int)valueOrDefault;
				}
			}
		}
		throw Bad("Expected exact integer");
	}

	private static string Text(PvfCompiledCell cell)
	{
		uint tag = cell.Tag;
		if (tag - 1 <= 1)
		{
			string text = cell.Text;
			if (text != null && text.Length > 0)
			{
				return text;
			}
		}
		throw Bad("Expected text cell");
	}

	private static int Positive(int n)
	{
		if (n <= 0)
		{
			throw Bad("Expected positive value");
		}
		return n;
	}

	private static int NonNegative(int n)
	{
		if (n < 0)
		{
			throw Bad("Expected nonnegative value");
		}
		return n;
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("CN Michaela CTP: " + reason);
	}
}
