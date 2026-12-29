using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfLegionCatalog
{
	public sealed record Area(int Town, int Index, int X, int Y);

	public sealed record Admission(string Difficulty, string Members, int[] UnverifiedFields, int Fame, int RecommendedFame);

	public sealed record Reward(string Difficulty, string Kind, int Weight, int Recipe, int Count);

	public sealed record CardReward(string Difficulty, int Recipe, int Count, int Weight, int[] UnverifiedFields);

	public sealed record Stage(string NameReference, int Dungeon, int Boss, int[] UnverifiedFields);

	public sealed record SeamlessLoading(int Phase, int Type, int Seconds, int PassiveObject);

	public sealed record ClearQuestReward(int Quest, int Phase, uint Recipe, uint Count);

	public sealed record SemiRaid(string Path, string LinkName, bool DirectMove, int OperationSelectSeconds, IReadOnlyList<Stage> Stages, WeeklyRotation? Rotation, int[] PhaseTransition);

	public sealed record Operation(int Id, int Type, int? Symbol, int Pool, int Weight, string MemberKind, int? FixedValue, int RecommendedFame, IReadOnlyList<PvfToken> RandomRange, int[] CoinRules, CardReward[] Rewards, CardReward[] DisconnectRewards)
	{
		public IReadOnlyList<PvfToken> Formula { get; set; } = Array.Empty<PvfToken>();
	}

	public sealed record Definition(string Name, int MinimumLevel, int Fatigue, int LastPhase, int WeeklyEntries, int PhaseRewardCount, int RetryCount, int ReselectCount, int? ResetDay, Area Recruiting, Area Waiting, Admission[] Admissions, IReadOnlyDictionary<string, Reward[]> Rewards, Reward[] DisconnectRewards, IReadOnlyDictionary<string, string> Files, IReadOnlyDictionary<int, Operation> Operations, IReadOnlyList<PvfToken> EntryRules, IReadOnlyList<PvfToken> SourceTokens)
	{
		public PvfLateLegionCatalog? LateRules { get; set; }

		public Stage[] Stages { get; set; } = Array.Empty<Stage>();

		public int? SelectionSeconds { get; set; }

		public int? DisconnectWaitSeconds { get; set; }

		public int? MovieSeconds { get; set; }

		public int? CounterDungeon { get; set; }

		public string RulesHash { get; set; } = "";

		public IReadOnlyDictionary<string, int[]> OperationModes { get; set; } = new Dictionary<string, int[]>();

		public IReadOnlyDictionary<int, int> ExtraPools { get; set; } = new Dictionary<int, int>();

		public WeeklyRotation? Rotation { get; set; }

		public SemiRaid? SemiRaid { get; set; }

		public string? SemiRaidLink { get; set; }

		public bool RewardOnlyLastPhase { get; set; }

		public bool UseFixedMemberCountAtStart { get; set; }

		public SeamlessLoading[] SeamlessLoadings { get; set; } = Array.Empty<SeamlessLoading>();

		public Cn110CloisterQuestRewards? CloisterQuestRewards { get; set; }

		public ClearQuestReward[] ClearQuestRewards { get; set; } = Array.Empty<ClearQuestReward>();
	}

	public sealed record OperationRange(string Members, string Difficulty, double Minimum, double Maximum, double Step);

	public sealed record WeeklyRotation(DateTime LocalBaseTime, int[][] Weeks)
	{
		public int[] At(DateTime gameLocalTime)
		{
			if (gameLocalTime.Kind == DateTimeKind.Utc)
			{
				throw new ArgumentException("Expected game-local time");
			}
			int num = (int)(((long)Math.Floor((gameLocalTime - LocalBaseTime).TotalDays / 7.0) % Weeks.Length + Weeks.Length) % Weeks.Length);
			return Weeks[num].ToArray();
		}
	}

	public sealed record OperationFormula(string Name, double Value);

	public const string SystemPath = "contents/system/legionsystem/legionsystem.cos";

	public static readonly IReadOnlyDictionary<string, string> OperationPaths = new Dictionary<string, string>(StringComparer.Ordinal)
	{
		["Ispins"] = "contents/2022/stolenlandispins/etc/stolenlandispins.etc",
		["Dimension Cloister"] = "contents/2022/dimensioncloister/etc/myresdimensioncloister.etc",
		["DuskyIsland"] = "contents/2023/duskyisland/etc/duskyisland.etc",
		["ForestOfAwakeningNormal"] = "contents/2024/forestofawakening/etc/forestofawakeningnormal.etc"
	};

	public static readonly IReadOnlyDictionary<string, string> SemiRaidPaths = new Dictionary<string, string>(StringComparer.Ordinal)
	{
		["ForestOfAwakeningNormal"] = "contents/2024/forestofawakening/etc/forestofawakeningnormal.etc",
		["ForestOfAwakeningHard"] = "contents/2024/forestofawakening/etc/forestofawakeninghard.etc"
	};

	public IReadOnlyDictionary<string, Definition> Definitions { get; }

	public PvfLegionCatalog(Func<string, IReadOnlyList<PvfToken>> read, PvfLateLegionCatalog? lateRules = null)
	{
		Dictionary<string, Definition> dictionary = new Dictionary<string, Definition>(StringComparer.Ordinal);
		foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(read("contents/system/legionsystem/legionsystem.cos"), "legion data set"))
		{
			string text = PvfSpecialFields.Text(item, "contents");
			IReadOnlyList<PvfToken> readOnlyList2;
			if (!OperationPaths.TryGetValue(text, out string value))
			{
				IReadOnlyList<PvfToken> readOnlyList = Array.Empty<PvfToken>();
				readOnlyList2 = readOnlyList;
			}
			else
			{
				readOnlyList2 = read(value);
			}
			IReadOnlyList<PvfToken> readOnlyList3 = readOnlyList2;
			IReadOnlyList<PvfToken> readOnlyList4;
			if (!SemiRaidPaths.TryGetValue(text, out string value2))
			{
				IReadOnlyList<PvfToken> readOnlyList = Array.Empty<PvfToken>();
				readOnlyList4 = readOnlyList;
			}
			else
			{
				readOnlyList4 = read(value2);
			}
			IReadOnlyList<PvfToken> readOnlyList5 = readOnlyList4;
			string text2 = ReadSemiRaidLink(item);
			SemiRaid semiRaid = ((readOnlyList5.Count == 0) ? null : LoadSemiRaid(value2, text2 ?? throw Bad("Missing semi-raid link " + text), HasTag(item, "is direct move area"), readOnlyList5));
			Dictionary<int, Operation> operations = ((readOnlyList3.Count > 0) ? LoadOperations(readOnlyList3) : new Dictionary<int, Operation>());
			Admission[] array = (from row in Rows(item, "enter data", 6)
				select new Admission(String(row[0]), String(row[1]), new int[2]
				{
					Number(row[2]),
					Number(row[3])
				}, NonNegative(row[4]), NonNegative(row[5]))).ToArray();
			if (array.Length == 0 || array.Select((Admission a) => (Difficulty: a.Difficulty, Members: a.Members)).Distinct().Count() != array.Length)
			{
				throw Bad("Ambiguous admissions " + text);
			}
			Dictionary<string, Reward[]> dictionary2 = new Dictionary<string, Reward[]>(StringComparer.Ordinal);
			foreach (IReadOnlyList<PvfToken> item2 in PvfSpecialFields.Blocks(item, "reward data"))
			{
				string text3 = PvfSpecialFields.Text(item2, "party type");
				if (!dictionary2.TryAdd(text3, Rewards(PvfSpecialFields.Field(item2, "data"))))
				{
					throw Bad("Repeated legion rewards " + text + "/" + text3);
				}
			}
			Dictionary<string, string> files = Rows(item, "file path list", 2).ToDictionary((PvfToken[] r) => String(r[0]), (PvfToken[] r) => String(r[1]).Replace('\\', '/').ToLowerInvariant());
			Definition definition = new Definition(text, Positive(item, "limit level"), NonNegative(item, "need fatigue"), NonNegative(item, "last phase"), NonNegative(item, "weekly enter count"), NonNegative(item, "phase reward count"), PvfSpecialFields.Integer(item, "dungeon retry count"), PvfSpecialFields.Integer(item, "operation reselect count"), PvfSpecialFields.OptionalInteger(item, "reset day"), ReadArea(item, "recruiting area info"), ReadArea(item, "waiting area info"), array, dictionary2, Rewards(PvfSpecialFields.Field(item, "ting reward data")), files, operations, PvfSpecialFields.Blocks(item, "entry data").SingleOrDefault() ?? Array.Empty<PvfToken>(), item)
			{
				Stages = (semiRaid?.Stages.ToArray() ?? (from r in Rows(item, "dungeon info data", 6)
					select new Stage(String(r[0]), Positive(r[1]), NonNegative(r[2]), new int[3]
					{
						Number(r[3]),
						Number(r[4]),
						Number(r[5])
					})).ToArray()),
				SelectionSeconds = (PvfSpecialFields.OptionalInteger(item, "operation select limit time") ?? semiRaid?.OperationSelectSeconds),
				DisconnectWaitSeconds = PvfSpecialFields.OptionalInteger(item, "disconn member wait time"),
				MovieSeconds = PvfSpecialFields.OptionalInteger(item, "movie time"),
				CounterDungeon = PvfSpecialFields.OptionalInteger(item, "incount dungeon index")
			};
			Definition definition2 = definition;
			bool flag = lateRules != null;
			if (flag)
			{
				bool flag2 = ((text == "Venus Legion" || text == "Apocalypse") ? true : false);
				flag = flag2;
			}
			definition2.RulesHash = (flag ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Fingerprint(item, readOnlyList3, readOnlyList5) + lateRules.Fingerprint))) : Fingerprint(item, readOnlyList3, readOnlyList5));
			Definition definition3 = definition;
			bool flag3 = ((text == "Venus Legion" || text == "Apocalypse") ? true : false);
			definition3.LateRules = (flag3 ? lateRules : null);
			definition.OperationModes = LoadOperationModes(readOnlyList3, operations);
			definition.ExtraPools = Rows(readOnlyList3, "extra operation select pool table", 2).ToDictionary((PvfToken[] r) => NonNegative(r[0]), (PvfToken[] r) => NonNegative(r[1]));
			definition.Rotation = semiRaid?.Rotation ?? LoadRotation(readOnlyList3);
			definition.SemiRaid = semiRaid;
			definition.SemiRaidLink = text2;
			definition.RewardOnlyLastPhase = HasTag(item, "reward window only last phase");
			definition.UseFixedMemberCountAtStart = HasTag(item, "use fix member count at start");
			definition.SeamlessLoadings = (from r in Rows(item, "seamless loading data", 4)
				select new SeamlessLoading(NonNegative(r[0]), Positive(r[1]), Positive(r[2]), Positive(r[3]))).ToArray();
			definition.ClearQuestRewards = Rows(readOnlyList5, "dungeon operation clear quest reward", 4)
                .Concat(Rows(readOnlyList3, "dungeon operation clear quest reward", 4))
                .Select(r => new ClearQuestReward(Positive(r[0]), NonNegative(r[1]), checked((uint)Positive(r[2])), checked((uint)Positive(r[3]))))
                .Distinct().ToArray();
			if (text == "Dimension Cloister") definition.CloisterQuestRewards = new Cn110CloisterQuestRewards(readOnlyList3, item);
			Definition definition4 = definition;
			switch (definition4.ResetDay)
			{
			default:
				flag3 = true;
				break;
			case null:
			case 0:
			case 1:
			case 2:
			case 3:
			case 4:
			case 5:
			case 6:
				flag3 = false;
				break;
			}
			if (!flag3)
			{
				int? disconnectWaitSeconds = definition4.DisconnectWaitSeconds;
				if (!disconnectWaitSeconds.HasValue || disconnectWaitSeconds.GetValueOrDefault() >= 0)
				{
					disconnectWaitSeconds = definition4.MovieSeconds;
					if ((!disconnectWaitSeconds.HasValue || disconnectWaitSeconds.GetValueOrDefault() >= 0) && definition4.RetryCount >= -1 && definition4.ReselectCount >= -1 && dictionary.TryAdd(text, definition4))
					{
						continue;
					}
				}
			}
			throw Bad("Invalid or repeated legion " + text);
		}
		if (dictionary.Count == 0)
		{
			throw Bad("No legion definitions");
		}
		foreach (Definition item3 in dictionary.Values.Where((Definition d) => (object)d.SemiRaid != null))
		{
			string semiRaidLink = item3.SemiRaidLink;
			if (semiRaidLink == null || semiRaidLink.Length <= 0 || !dictionary.TryGetValue(semiRaidLink, out var value3) || (object)value3.SemiRaid == null || value3.SemiRaidLink != item3.Name)
			{
				throw Bad("Unpaired semi-raid link " + item3.Name);
			}
		}
		Definitions = dictionary;
	}

	public ushort ChannelOpenEvent(string name)
	{
		if (!Definitions.TryGetValue(name, out Definition value))
		{
			throw Bad("Missing legion " + name);
		}
		PvfToken[][] array = (from row in Rows(value.SourceTokens, "int list", 2)
			where String(row[0]) == "ENABLE_CHANNEL_TAB_EVENT_ID"
			select row).ToArray();
		if (array.Length == 1)
		{
			int num = Number(array[0][1]);
			if (num > 0 && num <= 10999)
			{
				return checked((ushort)Number(array[0][1]));
			}
		}
		throw Bad("Missing or invalid channel open event for " + name);
	}

	public int CountdownMilliseconds(string name, Func<string, IReadOnlyList<PvfToken>> read)
	{
		if (!Definitions[name].Files.TryGetValue("START_ANI", out string value))
		{
			throw Bad("Missing legion countdown");
		}
		int num = 0;
		foreach (PvfSection item in from s in PvfTokens.Sections(read(value), quotedLabels: false)
			where s.Name == "delay"
			select s)
		{
			if (item.Values.Count != 1)
			{
				throw Bad("Invalid countdown frame");
			}
			num = checked(num + NonNegative(item.Values[0]));
		}
		if (num <= 0)
		{
			throw Bad("Empty legion countdown");
		}
		return num;
	}

	private static Dictionary<int, Operation> LoadOperations(IReadOnlyList<PvfToken> tokens)
	{
		Dictionary<int, Operation> dictionary = new Dictionary<int, Operation>();
		foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(tokens, "operation data set"))
		{
			Operation operation = new Operation(Positive(item, "index"), PvfSpecialFields.Integer(item, "type"), PvfSpecialFields.OptionalInteger(item, "card symbol index"), NonNegative(item, "select pool"), NonNegative(item, "probability"), PvfSpecialFields.Text(item, "member limit"), PvfSpecialFields.OptionalInteger(item, "type fixed value"), NonNegative(item, "recommend fame"), PvfSpecialFields.Field(item, "random range value"), PvfSpecialFields.Integers(item, "allow coin"), CardRewards(item, "reward data"), CardRewards(item, "ting reward data"))
			{
				Formula = PvfSpecialFields.Field(item, "operation formula").ToArray()
			};
			FormulaParameters(operation);
			if (!dictionary.TryAdd(operation.Id, operation))
			{
				throw Bad("Repeated legion operation");
			}
		}
		if (dictionary.Count == 0)
		{
			throw Bad("No legion operations");
		}
		return dictionary;
	}

	private static Reward[] Rewards(IReadOnlyList<PvfToken> tokens)
	{
		if (tokens.Count % 5 != 0)
		{
			throw Bad("Truncated legion reward");
		}
		return (from r in tokens.Chunk(5)
			select new Reward(String(r[0]), String(r[1]), NonNegative(r[2]), Positive(r[3]), NonNegative(r[4]))).ToArray();
	}

	private static CardReward[] CardRewards(IReadOnlyList<PvfToken> tokens, string name)
	{
		return (from r in Rows(tokens, name, 6)
			select new CardReward(String(r[0]), Positive(r[1]), Positive(r[2]), NonNegative(r[3]), new int[2]
			{
				Number(r[4]),
				Number(r[5])
			})).ToArray();
	}

	private static IEnumerable<PvfToken[]> Rows(IReadOnlyList<PvfToken> tokens, string name, int width)
	{
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(tokens, name);
		if (readOnlyList.Count % width != 0)
		{
			throw Bad("Truncated [" + name + "]");
		}
		return readOnlyList.Chunk(width);
	}

	private static Area ReadArea(IReadOnlyList<PvfToken> tokens, string name)
	{
		int[] array = PvfSpecialFields.Integers(tokens, name);
		if (array == null || array.Length != 4 || array[0] <= 0 || array[1] < 0 || array[2] < 0 || array[3] < 0)
		{
			throw Bad("Invalid [" + name + "]");
		}
		return new Area(array[0], array[1], array[2], array[3]);
	}

	private static string String(PvfToken token)
	{
		return token.Text ?? throw Bad("Expected string");
	}

	private static int Number(PvfToken token)
	{
		if (!token.IsInteger)
		{
			throw Bad("Expected integer");
		}
		return token.Bits;
	}

	private static int NonNegative(PvfToken token)
	{
		int num = Number(token);
		if (num < 0)
		{
			throw Bad("Negative value");
		}
		return num;
	}

	private static int Positive(PvfToken token)
	{
		int num = Number(token);
		if (num <= 0)
		{
			throw Bad("Nonpositive value");
		}
		return num;
	}

	private static int NonNegative(IReadOnlyList<PvfToken> tokens, string name)
	{
		int num = PvfSpecialFields.Integer(tokens, name);
		if (num < 0)
		{
			throw Bad(name);
		}
		return num;
	}

	private static int Positive(IReadOnlyList<PvfToken> tokens, string name)
	{
		int num = PvfSpecialFields.Integer(tokens, name);
		if (num <= 0)
		{
			throw Bad(name);
		}
		return num;
	}

	private static InvalidDataException Bad(string message)
	{
		return new InvalidDataException("CN legion: " + message);
	}

	public Operation[] OperationCandidates(string name, string difficulty, int pool)
	{
		Definition rule = Definitions[name];
		if (!rule.OperationModes.TryGetValue(difficulty, out int[] value))
		{
			throw Bad("Unknown operation difficulty " + name + "/" + difficulty);
		}
		return (from id in value
			select rule.Operations[id] into o
			where o.Pool == pool && o.Weight > 0
			select o).ToArray();
	}

	public static OperationRange[] Ranges(Operation operation)
	{
		IReadOnlyList<PvfToken> randomRange = operation.RandomRange;
		if (randomRange.Count % 5 != 0)
		{
			throw Bad("Truncated operation range");
		}
		return randomRange.Chunk(5).Select((PvfToken[] row) =>
		{
			double num = Numeric(row[2]);
			double num2 = Numeric(row[3]);
			double num3 = Numeric(row[4]);
			if (num > num2 || num3 < 0.0)
			{
				throw Bad("Invalid operation range");
			}
			return new OperationRange(String(row[0]), String(row[1]), num, num2, num3);
		}).ToArray();
	}

	public static OperationFormula[] FormulaParameters(Operation operation)
	{
		IReadOnlyList<PvfToken> formula = operation.Formula;
		if (formula.Count % 2 != 0)
		{
			throw Bad("Truncated operation formula");
		}
		return (from row in formula.Chunk(2)
			select new OperationFormula(String(row[0]), Numeric(row[1]))).ToArray();
	}

	private static double Numeric(PvfToken token)
	{
		double num;
		if (token.IsInteger)
		{
			num = token.Bits;
		}
		else
		{
			num = ((token.Kind == 2) ? ((double)token.Single) : double.NaN);
		}
		if (!double.IsFinite(num))
		{
			throw Bad("Non-numeric operation bound");
		}
		return num;
	}

	private static Dictionary<string, int[]> LoadOperationModes(IReadOnlyList<PvfToken> tokens, IReadOnlyDictionary<int, Operation> operations)
	{
		Dictionary<string, int[]> dictionary = new Dictionary<string, int[]>(StringComparer.Ordinal);
		foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(tokens, "operation table"))
		{
			foreach (IReadOnlyList<PvfToken> item2 in PvfSpecialFields.Blocks(item, "operation"))
			{
				string key = PvfSpecialFields.Text(item2, "type");
				int[] array = PvfSpecialFields.Integers(item2, "index");
				if (array.Length == 0 || array.Distinct().Count() != array.Length || array.Any((int id) => !operations.ContainsKey(id)) || !dictionary.TryAdd(key, array))
				{
					throw Bad("Invalid operation difficulty table");
				}
			}
		}
		if (operations.Count > 0 && dictionary.Count == 0)
		{
			throw Bad("Missing operation difficulty table");
		}
		foreach (Operation value in operations.Values)
		{
			Ranges(value);
		}
		return dictionary;
	}

	private static WeeklyRotation? LoadRotation(IReadOnlyList<PvfToken> tokens)
	{
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(tokens, "week base time");
		if (readOnlyList.Count == 0)
		{
			return null;
		}
		if (readOnlyList.Count != 1 || !DateTime.TryParseExact(String(readOnlyList[0]), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var result))
		{
			throw Bad("Invalid legion week base time");
		}
		int num = Positive(tokens, "week count");
		int count = Positive(tokens, "weekly dungeon count");
		int[] array = PvfSpecialFields.Integers(tokens, "weekly dungeon info");
		if (array.Length != checked(num * count) || array.Any((int i) => i < 0) || array.Chunk(count).Any((int[] row) => row.Distinct().Count() != count))
		{
			throw Bad("Invalid legion weekly rotation");
		}
		return new WeeklyRotation(result, array.Chunk(count).ToArray());
	}

	private static string Fingerprint(params IReadOnlyList<PvfToken>[] sources)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using (BinaryWriter binaryWriter = new BinaryWriter(memoryStream, Encoding.UTF8, leaveOpen: true))
		{
			foreach (IReadOnlyList<PvfToken> readOnlyList in sources)
			{
				binaryWriter.Write(readOnlyList.Count);
				foreach (PvfToken item in readOnlyList)
				{
					binaryWriter.Write(item.Kind);
					binaryWriter.Write(item.Bits);
					binaryWriter.Write(item.Text ?? "");
				}
			}
		}
		return Convert.ToHexString(SHA256.HashData(memoryStream.ToArray()));
	}

	private static bool HasTag(IReadOnlyList<PvfToken> tokens, string name)
	{
		return tokens.Any((PvfToken t) => t.Kind == 3 && string.Equals(t.Label, name, StringComparison.Ordinal));
	}

	private static string? ReadSemiRaidLink(IReadOnlyList<PvfToken> tokens)
	{
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(tokens, "link semi raid area");
		if (readOnlyList.Count == 0)
		{
			return null;
		}
		bool flag = readOnlyList.Count != 2 || !readOnlyList[0].IsInteger;
		if (!flag)
		{
			int bits = readOnlyList[0].Bits;
			bool flag2 = ((bits < 0 || bits > 1) ? true : false);
			flag = flag2;
		}
		if (!flag)
		{
			string text = readOnlyList[1].Text;
			if (text != null && text.Length > 0)
			{
				return text;
			}
		}
		throw Bad("Invalid [link semi raid area]");
	}

	private static SemiRaid LoadSemiRaid(string path, string linkName, bool directMove, IReadOnlyList<PvfToken> tokens)
	{
		Stage[] array = (from r in Rows(tokens, "dungeon info data", 6)
			select new Stage(String(r[0]), Positive(r[1]), Positive(r[2]), new int[3]
			{
				Number(r[3]),
				Number(r[4]),
				Number(r[5])
			})).ToArray();
		if (array.Length == 0 || array.Select((Stage s) => s.Dungeon).Distinct().Count() != array.Length || array.Select((Stage s) => s.Boss).Distinct().Count() != array.Length)
		{
			throw Bad("Invalid semi-raid stages " + path);
		}
		int valueOrDefault = PvfSpecialFields.OptionalInteger(tokens, "operation select limit time").GetValueOrDefault();
		if (valueOrDefault <= 0)
		{
			throw Bad("Missing semi-raid operation limit " + path);
		}
		int[] phaseTransition = PvfSpecialFields.Integers(tokens, "PHASE TRANSITION");
		WeeklyRotation rotation = LoadSemiRaidRotation(tokens, array.Length);
		return new SemiRaid(path, linkName, directMove, valueOrDefault, array, rotation, phaseTransition);
	}

	private static WeeklyRotation? LoadSemiRaidRotation(IReadOnlyList<PvfToken> tokens, int stageCount)
	{
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(tokens, "week base time");
		if (readOnlyList.Count == 0)
		{
			return null;
		}
		if (readOnlyList.Count == 1)
		{
			string text = readOnlyList[0].Text;
			if (text != null && DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var result))
			{
				int valueOrDefault = PvfSpecialFields.OptionalInteger(tokens, "week count").GetValueOrDefault();
				int[] array = PvfSpecialFields.Integers(tokens, "weekly dungeon info");
				if (valueOrDefault <= 0 || array.Length == 0 || array.Length % valueOrDefault != 0 || array.Length / valueOrDefault > stageCount || array.Any((int i) => i < 0 || i >= stageCount) || array.Chunk(array.Length / valueOrDefault).Any((int[] row) => row.Distinct().Count() != row.Length))
				{
					throw Bad("Invalid semi-raid weekly dungeon rotation");
				}
				return new WeeklyRotation(result, array.Chunk(array.Length / valueOrDefault).ToArray());
			}
		}
		throw Bad("Invalid semi-raid week base time");
	}
}
