using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfLateLegionCatalog
{
	public sealed record Operation(int Id, int Type, int Symbol, string Difficulty, string MemberKind, int RecommendedFame, int FixedValue, int[] CoinPairs, PvfLegionCatalog.CardReward[] Rewards, PvfLegionCatalog.CardReward[] DisconnectRewards, PvfLegionCatalog.CardReward[] HonorRewards)
	{
		public string? Formula { get; set; }

		public int? FormulaValue { get; set; }

		public IReadOnlyDictionary<int, int> PhaseSeconds { get; set; } = new Dictionary<int, int>();

		public int[][] GateScheduleRows { get; set; } = Array.Empty<int[]>();

		public int[][] GateFlowRows { get; set; } = Array.Empty<int[]>();

		public PvfCompiledCell[] GateCloseWarnings { get; set; } = Array.Empty<PvfCompiledCell>();

		public int[] FinalDamageRates { get; set; } = Array.Empty<int>();
	}

	public sealed record Relic(byte Id, uint Monster, string Formula, IReadOnlyDictionary<int, int> FinalDamageRates, int TargetType, uint TargetMonster);

	public sealed record Attack(int DelayMilliseconds, int[] RelativeOffset);

	public sealed record Duties(int JumpZThreshold, Attack Normal, Attack Jump, uint GuardianObject, uint[] GetEffects, uint[] EnableEffects, uint ChainLineObject, PvfCompiledTable Source);

	public const string VenusPath = "contents/2025/venus/etc/venus.cos";

	public const string ApocalypsePath = "contents/2026/apocalypse/etc/apocalypse.ctp";

	public const string DutyPath = "contents/2026/apocalypse/etc/dungeonskillinfo.ctp";

	public IReadOnlyDictionary<int, Operation> VenusOperations { get; }

	public IReadOnlyList<int> VenusHpMultiples { get; }

	public IReadOnlyDictionary<byte, Relic> Relics { get; }

	public IReadOnlyDictionary<int, Operation> ApocalypseOperations { get; }

	public IReadOnlyDictionary<int, int[]> RoleLimitRows { get; }

	public IReadOnlyDictionary<int, IReadOnlyDictionary<uint, int>> ApocalypseRoleLimits { get; }

	public PvfLegionCatalog.Area ApocalypseWaiting { get; }

	public Duties ApocalypseDuties { get; }

	public PvfCompiledTable ApocalypseSource { get; }

	public string Fingerprint { get; }

	public int VenusClearQuest { get; }

	public int[] VenusClearQuestReward { get; }

	public PvfLateLegionCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, PvfCompiledTable> compiled)
	{
		IReadOnlyList<PvfToken> readOnlyList = read("contents/2025/venus/etc/venus.cos");
		PvfCompiledTable apocalypse = compiled("contents/2026/apocalypse/etc/apocalypse.ctp");
		PvfCompiledTable pvfCompiledTable = compiled("contents/2026/apocalypse/etc/dungeonskillinfo.ctp");
		ValidateTable(apocalypse, "contents/2026/apocalypse/etc/apocalypse.ctp");
		ValidateTable(pvfCompiledTable, "contents/2026/apocalypse/etc/dungeonskillinfo.ctp");
		VenusOperations = PvfSpecialFields.Blocks(readOnlyList, "operation data set").Select(VenusOperation).ToDictionary((Operation o) => o.Id);
		int[] array = PvfSpecialFields.Integers(readOnlyList, "hp multiple table");
		if (array.Length == 0 || array.Any((int v) => (v < 1 || v > 255) ? true : false) || array.Distinct().Count() != array.Length)
		{
			throw Bad("Invalid Venus HP multiple table");
		}
		VenusHpMultiples = Array.AsReadOnly(array);
		Relics = PvfSpecialFields.Blocks(readOnlyList, "relic data set").Select(RelicOf).ToDictionary((Relic r) => r.Id);
		if (!VenusOperations.Keys.Order().SequenceEqual(new int[4] { 1, 2, 3, 5 }) || !Relics.Keys.Order().SequenceEqual(from i in Enumerable.Range(0, 7)
			select (byte)i))
		{
			throw Bad("Unresolved Venus operation/relic dialect");
		}
		VenusClearQuest = Positive(PvfSpecialFields.Integer(readOnlyList, "dungeon operation clear quest index"));
		VenusClearQuestReward = PvfSpecialFields.Integers(readOnlyList, "dungeon operation clear quest reward");
		int[] venusClearQuestReward = VenusClearQuestReward;
		if (venusClearQuestReward == null || venusClearQuestReward.Length != 3 || venusClearQuestReward[0] <= 0 || venusClearQuestReward[1] <= 0 || venusClearQuestReward[2] <= 0)
		{
			throw Bad("Invalid Venus clear quest reward tuple");
		}
		ApocalypseSource = apocalypse;
		ApocalypseOperations = (from r in apocalypse.Records
			where r.Parent == -1 && r.Name == "[operation data set]"
			select ApocalypseOperation(apocalypse, r.Index)).ToDictionary((Operation o) => o.Id);
		if (!ApocalypseOperations.Keys.Order().SequenceEqual(new int[4] { 1, 2, 3, 5 }))
		{
			throw Bad("Unresolved Apocalypse operation dialect");
		}
		int[] array2 = Numbers(Child(apocalypse, -1, "[party waiting area]"));
		if (array2 == null || array2.Length != 4 || array2[0] <= 0 || array2[1] < 0 || array2[2] < 0 || array2[3] < 0)
		{
			throw Bad("Invalid Apocalypse waiting area");
		}
		ApocalypseWaiting = new PvfLegionCatalog.Area(array2[0], array2[1], array2[2], array2[3]);
		int roles = Child(apocalypse, -1, "[role per member limit]").Index;
		int[][] array3 = apocalypse.Records.Where((PvfCompiledRecord r) => r.Parent == roles && r.Name == "[member]").Select(Numbers).ToArray();
		if (array3.Any((int[] row) =>
		{
			bool flag = row.Length < 2;
			if (!flag)
			{
				int num = row[0];
				bool flag2 = ((num < 1 || num > 4) ? true : false);
				flag = flag2;
			}
			return flag;
		}) || array3.Select((int[] row) => row[0]).Distinct().Count() != array3.Length)
		{
			throw Bad("Invalid owned member-role row");
		}
		RoleLimitRows = array3.ToDictionary((int[] row) => row[0], (int[] row) => row[1..]);
		if (!RoleLimitRows.Keys.Order().SequenceEqual(new int[4] { 1, 2, 3, 4 }) || RoleLimitRows.Any((KeyValuePair<int, int[]> r) => r.Value.Length == 0 || r.Value.Any((int v) => v < 0)))
		{
			throw Bad("Invalid Apocalypse member-role rows");
		}
		ApocalypseRoleLimits = ((IEnumerable<KeyValuePair<int, int[]>>)RoleLimitRows).ToDictionary((Func<KeyValuePair<int, int[]>, int>)((KeyValuePair<int, int[]> row) => row.Key), (Func<KeyValuePair<int, int[]>, IReadOnlyDictionary<uint, int>>)((KeyValuePair<int, int[]> row) =>
		{
			int num = row.Value.Length;
			bool flag = ((num == 2 || num == 4) ? true : false);
			if (!flag || row.Value.Chunk(2).Any((int[] p) =>
			{
				int num2 = p[0];
				return ((num2 < 1 || num2 > 2) ? true : false) || p[1] <= 0;
			}) || (from p in row.Value.Chunk(2)
				select p[0]).Distinct().Count() != row.Value.Length / 2 || row.Value.Chunk(2).Sum((Func<int[], long>)((int[] p) => p[1])) > 4)
			{
				throw Bad("Invalid owned Apocalypse role capacity pairs");
			}
			return row.Value.Chunk(2).ToDictionary((int[] p) => (uint)p[0], (int[] p) => p[1]);
		}));
		ApocalypseDuties = ReadDuties(pvfCompiledTable);
		using MemoryStream memoryStream = new MemoryStream();
		using (BinaryWriter binaryWriter = new BinaryWriter(memoryStream, Encoding.UTF8, leaveOpen: true))
		{
			binaryWriter.Write(readOnlyList.Count);
			foreach (PvfToken item in readOnlyList)
			{
				binaryWriter.Write(item.Kind);
				binaryWriter.Write(item.Bits);
				binaryWriter.Write(item.Text ?? "");
			}
			binaryWriter.Write(apocalypse.Sha256);
			binaryWriter.Write(pvfCompiledTable.Sha256);
		}
		Fingerprint = Convert.ToHexString(SHA256.HashData(memoryStream.ToArray())).ToLowerInvariant();
	}

	public Operation ApocalypseSelectedOperation(byte choice)
	{
		bool flag = (((uint)choice <= 2u || choice == 4) ? true : false);
		if (!flag || !ApocalypseOperations.TryGetValue(choice + 1, out Operation value))
		{
			throw Bad("Unowned Apocalypse operation choice");
		}
		return value;
	}

	public int ApocalypseRoleCapacity(int memberCount, uint role)
	{
		bool flag = role - 1 <= 1;
		if (!flag || !ApocalypseRoleLimits.TryGetValue(memberCount, out IReadOnlyDictionary<uint, int> value))
		{
			throw Bad("Unowned Apocalypse member count or role");
		}
		return value.GetValueOrDefault(role, -1);
	}

	public int ApocalypseTerminalPhase(byte choice)
	{
		if (choice == byte.MaxValue)
		{
			return -1;
		}
		int id = ApocalypseSelectedOperation(choice).Id;
		bool flag = (uint)(id - 2) <= 1u;
		return flag ? 5 : 3;
	}

	public int ApocalypseCoinLimit(byte choice, sbyte contextKey)
	{
		int[][] source = ApocalypseSelectedOperation(choice).CoinPairs.Chunk(2).ToArray();
		return source.Where((int[] p) => p[0] == contextKey).Select((Func<int[], int?>)((int[] p) => p[1])).SingleOrDefault() ?? source.Where((int[] p) => p[0] == -1).Select((Func<int[], int?>)((int[] p) => p[1])).SingleOrDefault()
			.GetValueOrDefault();
	}

	private static Operation VenusOperation(IReadOnlyList<PvfToken> block)
	{
		int id = Positive(PvfSpecialFields.Integer(block, "index"));
		PvfLegionCatalog.CardReward[] rewards = Rewards(PvfSpecialFields.Field(block, "reward data"));
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(block, "operation formula");
		if (readOnlyList != null && readOnlyList.Count == 2)
		{
			PvfToken pvfToken = readOnlyList[0];
			if ((object)pvfToken != null && pvfToken.Text != null)
			{
				PvfToken pvfToken2 = readOnlyList[1];
				if ((object)pvfToken2 != null && pvfToken2.IsInteger)
				{
					return Common(id, PvfSpecialFields.Integer(block, "type"), PvfSpecialFields.Integer(block, "card symbol index"), PvfSpecialFields.Text(block, "member limit"), PvfSpecialFields.Integer(block, "recommend fame"), PvfSpecialFields.Integer(block, "type fixed value"), PvfSpecialFields.Integers(block, "allow coin"), rewards, Rewards(PvfSpecialFields.Field(block, "ting reward data")), Rewards(PvfSpecialFields.Field(block, "honor reward data"))) with
					{
						Formula = readOnlyList[0].Text,
						FormulaValue = readOnlyList[1].Bits
					};
				}
			}
		}
		throw Bad("Unresolved Venus operation formula");
	}

	private static Relic RelicOf(IReadOnlyList<PvfToken> block)
	{
		int num = PvfSpecialFields.Integer(block, "id");
		int monster = Positive(PvfSpecialFields.Integer(block, "monster index"));
		if ((num < 0 || num > 6) ? true : false)
		{
			throw Bad("Invalid relic ID");
		}
		int[] array = PvfSpecialFields.Integers(block, "final damage rate");
		if (array.Length == 0 || array.Length % 2 != 0 || array.Where((int _, int i) => i % 2 == 1).Any((int v) => v < 0))
		{
			throw Bad("Invalid relic damage pairs");
		}
		int[] array2 = PvfSpecialFields.Integers(PvfSpecialFields.Blocks(block, "final damage apply monster").Single(), "type");
		if (array2 == null || array2.Length != 2 || array2[0] < 0 || array2[1] <= 0)
		{
			throw Bad("Invalid relic target tuple");
		}
		return new Relic((byte)num, (uint)monster, PvfSpecialFields.Text(block, "formula key"), array.Chunk(2).ToDictionary((int[] r) => r[0], (int[] r) => r[1]), array2[0], (uint)array2[1]);
	}

	private static Operation ApocalypseOperation(PvfCompiledTable source, int parent)
	{
		PvfLegionCatalog.CardReward[] rewards = CompiledRewards(Child(source, parent, "[reward data]"));
		PvfCompiledRecord pvfCompiledRecord = OptionalChild(source, parent, "[allow coin]");
		int[] array = Numbers(Child(source, parent, "[phase info]"));
		if (array.Length != 12 || array.Where((int v, int i) => i % 2 == 1).Any((int v) => v <= 0) || !array.Where((int _, int i) => i % 2 == 0).SequenceEqual(Enumerable.Range(0, 6)))
		{
			throw Bad("Invalid Apocalypse phase clocks");
		}
		int[][] array2 = FiveRows(Numbers(Child(source, parent, "[gate schedule]")));
		int[][] array3 = FiveRows(Numbers(Child(source, parent, "[gateflow]")));
		ValidateGateRows(array2, array3);
		int[] array4 = Numbers(Child(source, parent, "[keldon xavi final damage rate]"));
		if (array4.Length != 6 || array4.Any((int v) => v < 0))
		{
			throw Bad("Invalid Apocalypse phase damage vector");
		}
		int id = One(source, parent, "[index]");
		int type = One(source, parent, "[type]");
		int symbol = One(source, parent, "[card Symbol Index]");
		string members = Text(Child(source, parent, "[member limit]"));
		int fame = One(source, parent, "[recommend fame]");
		int fixedValue = One(source, parent, "[type fixed value]");
		int[] coins = (((object)pvfCompiledRecord == null) ? Array.Empty<int>() : Numbers(pvfCompiledRecord));
		return Common(id, type, symbol, members, fame, fixedValue, coins, rewards, CompiledRewards(Child(source, parent, "[ting reward data]")), Array.Empty<PvfLegionCatalog.CardReward>()) with
		{
			PhaseSeconds = array.Chunk(2).ToDictionary((int[] r) => r[0], (int[] r) => r[1]),
			GateScheduleRows = array2,
			GateFlowRows = array3,
			GateCloseWarnings = (OptionalChild(source, parent, "[gate close warning]")?.Cells.ToArray() ?? Array.Empty<PvfCompiledCell>()),
			FinalDamageRates = array4
		};
	}

	private static void ValidateGateRows(int[][] schedule, int[][] flow)
	{
		if (schedule.Length > 4 || schedule.Any((int[] r) => r[0] <= 0) || schedule.Select((int[] r) => r[0]).Distinct().Count() != schedule.Length || flow.Any((int[] r) =>
		{
			int num3 = r[0];
			return ((num3 < 1 || num3 > 5) ? true : false) || r.Skip(1).Any((int v) => (v < -1 || v > 5) ? true : false);
		}) || flow.Select((int[] r) => r[0]).Distinct().Count() != flow.Length)
		{
			throw Bad("Invalid owned Apocalypse gate row keys or width");
		}
		HashSet<int> keys = flow.Select((int[] r) => r[0]).ToHashSet();
		if (schedule.Any((int[] r) => r.Skip(1).Any((int v) => v < 0 || (v != 0 && !keys.Contains(v)))))
		{
			throw Bad("Apocalypse schedule references an absent owned flow");
		}
		for (int num = 0; num < flow.Length; num++)
		{
			for (int num2 = num + 1; num2 < flow.Length; num2++)
			{
				if (((ReadOnlySpan<int>)flow[num].AsSpan(1)).SequenceEqual((ReadOnlySpan<int>)flow[num2].AsSpan(1)))
				{
					throw Bad("Apocalypse different flow keys duplicate the same route vector");
				}
			}
		}
	}

	private static Operation Common(int id, int type, int symbol, string members, int fame, int fixedValue, int[] coins, PvfLegionCatalog.CardReward[] rewards, PvfLegionCatalog.CardReward[] disconnected, PvfLegionCatalog.CardReward[] honor)
	{
		string[] difficulties = rewards.Select((PvfLegionCatalog.CardReward r) => r.Difficulty).Distinct().ToArray();
		if (id <= 0 || type <= 0 || symbol < 0 || fame < 0 || fixedValue < 0 || difficulties.Length != 1 || members != "party" || coins.Length % 2 != 0 || coins.Chunk(2).Any((int[] r) => r[0] < -1 || r[0] > 127 || r[1] < 0) || (from r in coins.Chunk(2)
			select r[0]).Distinct().Count() != coins.Length / 2 || disconnected.Concat(honor).Any((PvfLegionCatalog.CardReward r) => r.Difficulty != difficulties[0]))
		{
			throw Bad("Invalid independent late-legion operation");
		}
		return new Operation(id, type, symbol, difficulties[0], members, fame, fixedValue, coins, rewards, disconnected, honor);
	}

	private static PvfLegionCatalog.CardReward[] Rewards(IReadOnlyList<PvfToken> tokens)
	{
		if (tokens.Count % 6 != 0)
		{
			throw Bad("Truncated operation reward tuple");
		}
		return (from r in tokens.Chunk(6)
			select new PvfLegionCatalog.CardReward(r[0].Text ?? throw Bad("Missing reward difficulty"), Positive(Number(r[1])), Positive(Number(r[2])), NonNegative(Number(r[3])), new int[2]
			{
				Number(r[4]),
				Number(r[5])
			})).ToArray();
	}

	private static PvfLegionCatalog.CardReward[] CompiledRewards(PvfCompiledRecord row)
	{
		if (row.Cells.Length % 6 != 0)
		{
			throw Bad("Truncated CTP reward tuple");
		}
		return (from r in row.Cells.Chunk(6)
			select new PvfLegionCatalog.CardReward(r[0].Text ?? throw Bad("Missing CTP reward difficulty"), Positive(Number(r[1])), Positive(Number(r[2])), NonNegative(Number(r[3])), new int[2]
			{
				Number(r[4]),
				Number(r[5])
			})).ToArray();
	}

	private static Duties ReadDuties(PvfCompiledTable source)
	{
		int skirmisher = Child(source, -1, "[skirmisher info]").Index;
		int objects = Child(source, -1, "[passive object index]").Index;
		return new Duties(NonNegative(One(source, skirmisher, "[jump z threshold]")), AttackOf("[nomal attack]"), AttackOf("[jump attack]"), (uint)Positive(One(source, objects, "[gaurdian]")), Effects("[role get effect]"), Effects("[role enable effect]"), (uint)Positive(One(source, objects, "[skir chainline effect]")), source);
		Attack AttackOf(string name)
		{
			int index = Child(source, skirmisher, name).Index;
			int[] array = Numbers(Child(source, index, "[relative offset]"));
			if (array.Length != 3)
			{
				throw Bad("Invalid authored duty attack offset");
			}
			return new Attack(NonNegative(One(source, index, "[delay ani time]")), array);
		}
		uint[] Effects(string name)
		{
			int[] array = Numbers(Child(source, objects, name));
			if (array.Length != 2 || array.Any((int v) => v <= 0))
			{
				throw Bad("Invalid authored duty effects");
			}
			return array.Select((int v) => (uint)v).ToArray();
		}
	}

	private static void ValidateTable(PvfCompiledTable source, string path)
	{
		if (source.Path != path || source.Sha256.Length != 64 || source.Sha256.Any((char c) => !Uri.IsHexDigit(c)) || source.Header.Length != 9 || source.Header[0] != 1 || source.Header[1] != source.Records.Length || source.Records.Where((PvfCompiledRecord pvfCompiledRecord, int i) => pvfCompiledRecord.Index != i || pvfCompiledRecord.Parent < -1 || pvfCompiledRecord.Parent >= i).Any())
		{
			throw Bad("Incompatible late-legion compiled table identity");
		}
		PvfCompiledRecord[] records = source.Records;
		foreach (PvfCompiledRecord r in records)
		{
			PvfCompiledReference[] references = r.References;
			foreach (PvfCompiledReference reference in references)
			{
				if (reference.Records.Any((ulong i) => i >= (ulong)source.Records.Length || source.Records[i].Parent != r.Index || source.Records[i].Name != reference.Name))
				{
					throw Bad("Compiled table child reference crosses its owner");
				}
			}
		}
	}

	private static PvfCompiledRecord? OptionalChild(PvfCompiledTable table, int parent, string name)
	{
		PvfCompiledRecord[] array = table.Records.Where((PvfCompiledRecord r) => r.Parent == parent && r.Name == name).ToArray();
		if (array.Length > 1)
		{
			throw Bad("Ambiguous owned CTP field: " + name);
		}
		return array.SingleOrDefault();
	}

	private static PvfCompiledRecord Child(PvfCompiledTable table, int parent, string name)
	{
		return OptionalChild(table, parent, name) ?? throw Bad("Missing owned CTP field: " + name);
	}

	private static int[] Numbers(PvfCompiledRecord row)
	{
		return row.Cells.Select(Number).ToArray();
	}

	private static int Number(PvfCompiledCell cell)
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
		throw Bad("Expected exact CTP integer");
	}

	private static int Number(PvfToken token)
	{
		if (!token.IsInteger)
		{
			throw Bad("Expected token integer");
		}
		return token.Bits;
	}

	private static int One(PvfCompiledTable table, int parent, string name)
	{
		int[] array = Numbers(Child(table, parent, name));
		if (array != null && array.Length == 1)
		{
			return array[0];
		}
		throw Bad("Expected scalar CTP field");
	}

	private static string Text(PvfCompiledRecord row)
	{
		PvfCompiledCell[] cells = row.Cells;
		if (cells != null && cells.Length == 1)
		{
			PvfCompiledCell pvfCompiledCell = cells[0];
			if ((object)pvfCompiledCell != null)
			{
				string text = pvfCompiledCell.Text;
				if (text != null && text.Length > 0)
				{
					return text;
				}
			}
		}
		throw Bad("Expected CTP text");
	}

	private static int[][] FiveRows(int[] values)
	{
		if (values.Length == 0 || values.Length % 5 != 0)
		{
			throw Bad("Truncated positional gate row");
		}
		return values.Chunk(5).ToArray();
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

	private static InvalidDataException Bad(string message)
	{
		return new InvalidDataException("CN late legion: " + message);
	}
}
