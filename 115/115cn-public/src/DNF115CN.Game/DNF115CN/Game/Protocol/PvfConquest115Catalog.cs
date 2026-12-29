using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfApostateCastleCatalog
{
	public sealed record Position(int X, int Y);

	public sealed record Cell(string Kind, Position Position, int Map);

	public sealed record Maze(int Index, Position Start, Position Phase1Start, Position Boss, Cell[] Cells);

	public sealed record Warp(Position From, Position To);

	public const string Path = "contents/2026/castleoftheapostate/etc/castleoftheapostate.ctp";

	public const string DungeonPath = "contents/2026/castleoftheapostate/dungeon/castleoftheapostate.dgn";

	public const int ChannelType = 117;

	public const string ChannelToken = "[castle_of_apostate]";

	public int Dungeon { get; }

	public int CounterDungeon { get; }

	public int MinimumLevel { get; }

	public int BasisLevel { get; }

	public int RequiredFame { get; }

	public int Capacity { get; }

	public int Fatigue { get; }

	public int TimeLimitSeconds { get; }

	public int StartSeconds { get; }

	public int RewardSeconds { get; }

	public int DisconnectSeconds { get; }

	public int WeeklyEntries { get; }

	public int WeeklyRewards { get; }

	public int CoinLimit { get; }

	public int CoinCorrectionCount { get; }

	public int BossMonster { get; }

	public int HiddenNamedMonster { get; }

	public Position HiddenNamedPos { get; }

	public Position[] HiddenNamedConditions { get; }

	public Position Phase0Start { get; }

	public Position Phase1Start { get; }

	public Position GatePos { get; }

	public PvfLegionCatalog.Area Recruiting { get; }

	public PvfLegionCatalog.Area Waiting { get; }

	public Maze[] Mazes { get; }

	public Warp[] Warps { get; }

	public PvfConquest115DropPool Drops { get; }

	public string RulesHash { get; }

	public PvfApostateCastleCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, PvfCompiledTable> readTable, IReadOnlyDictionary<int, string> dungeons, Func<uint, PvfContentRecord?> findEquipment, Func<uint, PvfContentRecord?> findStackable)
	{
		PvfApostateCastleCatalog pvfApostateCastleCatalog = this;
		PvfCompiledTable ctp = readTable("contents/2026/castleoftheapostate/etc/castleoftheapostate.ctp");
		IReadOnlyList<PvfToken> readOnlyList = read("contents/2026/castleoftheapostate/dungeon/castleoftheapostate.dgn");
		Dungeon = dungeons.Single((KeyValuePair<int, string> r) => r.Value.Replace('\\', '/').Equals("contents/2026/castleoftheapostate/dungeon/castleoftheapostate.dgn", StringComparison.OrdinalIgnoreCase)).Key;
		CounterDungeon = PvfCompiledTableHelpers.PositiveInt(ctp, -1L, "[incount dungeon index]");
		if (CounterDungeon != Dungeon)
		{
			throw Bad("incount dungeon mismatch");
		}
		MinimumLevel = PositiveToken(readOnlyList, "minimum required level");
		BasisLevel = PositiveToken(readOnlyList, "basis level");
		RequiredFame = ReadRequiredFame(read("etc/dungeonetc/antievilinfo.etc"), Dungeon);
		Capacity = PvfCompiledTableHelpers.PositiveInt(ctp, -1L, "[member limit for client]");
		Fatigue = PvfCompiledTableHelpers.PositiveInt(ctp, -1L, "[need fatigue]");
		TimeLimitSeconds = PvfCompiledTableHelpers.PositiveInt(ctp, -1L, "[dungeon clear limit time]");
		StartSeconds = PvfCompiledTableHelpers.PositiveInt(ctp, -1L, "[start time]");
		RewardSeconds = PvfCompiledTableHelpers.OptionalInt(ctp, -1L, "[reward time]") ?? 2;
		DisconnectSeconds = PvfCompiledTableHelpers.PositiveInt(ctp, -1L, "[disconnect wait time]");
		WeeklyEntries = PvfCompiledTableHelpers.PositiveInt(ctp, -1L, "[weekly max dungeon incount]");
		WeeklyRewards = PvfCompiledTableHelpers.PositiveInt(ctp, -1L, "[weekly max reward count]");
		CoinLimit = PositiveToken(readOnlyList, "coin limit");
		CoinCorrectionCount = PvfCompiledTableHelpers.OptionalInt(ctp, -1L, "[coin correction count]") ?? 2;
		Recruiting = PvfCompiledTableHelpers.ReadArea(ctp, -1L, "[recruiting area]");
		Waiting = PvfCompiledTableHelpers.ReadArea(ctp, -1L, "[party waiting area]");
		PvfCompiledRecord pvfCompiledRecord = PvfCompiledTableHelpers.Field(ctp, -1L, "[boss name]");
		if (pvfCompiledRecord.Cells.Length < 2)
		{
			throw Bad("boss name");
		}
		BossMonster = PvfCompiledTableHelpers.Number(pvfCompiledRecord.Cells[0]);
		PvfCompiledRecord pvfCompiledRecord2 = PvfCompiledTableHelpers.Field(ctp, -1L, "[hidden named disappear condition]");
		HiddenNamedMonster = PvfCompiledTableHelpers.PositiveInt(ctp, pvfCompiledRecord2.Index, "[monster index]");
		HiddenNamedPos = Coordinate(PvfCompiledTableHelpers.Integers(ctp, pvfCompiledRecord2.Index, "[named pos]"));
		int[] array = PvfCompiledTableHelpers.Integers(ctp, pvfCompiledRecord2.Index, "[condition pos]");
		if (array.Length == 0 || array.Length % 2 != 0)
		{
			throw Bad("hidden named conditions");
		}
		HiddenNamedConditions = array.Chunk(2).Select(Coordinate).ToArray();
		PvfCompiledRecord pvfCompiledRecord3 = PvfCompiledTableHelpers.Field(ctp, -1L, "[dungeon phase]");
		PvfCompiledRecord[] source = PvfCompiledTableHelpers.Children(ctp, pvfCompiledRecord3.Index, "[phase]").ToArray();
		PvfCompiledRecord pvfCompiledRecord4 = source.Single((PvfCompiledRecord p) => PvfCompiledTableHelpers.OptionalInt(ctp, p.Index, "[order]") == 0);
		PvfCompiledRecord pvfCompiledRecord5 = source.Single((PvfCompiledRecord p) => PvfCompiledTableHelpers.OptionalInt(ctp, p.Index, "[order]") == 1);
		Phase0Start = Coordinate(PvfCompiledTableHelpers.Integers(ctp, pvfCompiledRecord4.Index, "[start pos]"));
		GatePos = Coordinate(PvfCompiledTableHelpers.Integers(ctp, pvfCompiledRecord4.Index, "[gate pos]"));
		Phase1Start = Coordinate(PvfCompiledTableHelpers.Integers(ctp, pvfCompiledRecord5.Index, "[start pos]"));
		PvfToken[] tokens = readOnlyList.ToArray();
		int[] starts = (from p in tokens.Select((PvfToken t, int i) => (t: t, i: i))
			where p.t.Kind == 3 && p.t.Label == "maze info"
			select p.i).ToArray();
		Mazes = starts.Select((int start, int index) =>
		{
			PvfToken[] subArray = tokens[start..((index + 1 < starts.Length) ? starts[index + 1] : tokens.Length)];
			IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Field(subArray, "map specification");
			if (readOnlyList2.Count == 0 || readOnlyList2.Count % 4 != 0)
			{
				throw Bad("maze map specification");
			}
			Cell[] cells = readOnlyList2.Chunk(4).Select((PvfToken[] row) =>
			{
				string text = row[0].Text;
				if (text != "map" && text != "boss")
				{
					throw Bad("maze cell kind");
				}
				return new Cell(text, Coordinate(new int[2]
				{
					Number(row[1]),
					Number(row[2])
				}), Number(row[3]));
			}).ToArray();
			Position start2 = Coordinate(PvfSpecialFields.Integers(subArray, "default start map"));
			Position boss = Coordinate(PvfSpecialFields.Integers(subArray, "boss map"));
			return new Maze(index, start2, pvfApostateCastleCatalog.Phase1Start, boss, cells);
		}).ToArray();
		if (Mazes.Length == 0)
		{
			throw Bad("empty mazes");
		}
		Warps = (from w in PvfAdventureBuilder.Warps(tokens)
			select new Warp(new Position(w.Item1, w.Item2), new Position(w.Item3, w.Item4))).ToArray();
		Warps = (from w in PvfAdventureBuilder.Warps(readOnlyList.ToArray())
			select new Warp(new Position(w.Item1, w.Item2), new Position(w.Item3, w.Item4))).ToArray();
		Drops = new PvfConquest115DropPool(readOnlyList, ctp, read("etc/dungeondroptablebygroup.etc"), findEquipment, findStackable, requireHighestEquipmentLevel: true);
		RulesHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			Ctp = ctp.Sha256,
			Dgn = readOnlyList.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text }).ToArray()
		})));
	}

	public Maze SelectMaze(Random random)
	{
		return Mazes[random.Next(Mazes.Length)];
	}

	internal static int ReadRequiredFame(IReadOnlyList<PvfToken> antiEvilTokens, int dungeon)
	{
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Blocks(antiEvilTokens, "specific info").FirstOrDefault((IReadOnlyList<PvfToken> r) => PvfSpecialFields.OptionalInteger(r, "dungeon index") == dungeon);
		if (readOnlyList == null)
		{
			return 0;
		}
		IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Blocks(readOnlyList, "difficult").FirstOrDefault();
		if (readOnlyList2 != null && readOnlyList2.Count >= 2 && readOnlyList2[1].IsInteger && readOnlyList2[1].Bits > 0)
		{
			return readOnlyList2[1].Bits;
		}
		return 0;
	}

	internal static Position Coordinate(int[] values)
	{
		if (values.Length != 2 || values[0] < 0 || values[0] > 255 || values[1] < 0 || values[1] > 255)
		{
			throw new InvalidDataException("Invalid Conquest 115 coordinate");
		}
		return new Position(values[0], values[1]);
	}

	internal static int PositiveToken(IReadOnlyList<PvfToken> tokens, string label)
	{
		int num = PvfSpecialFields.Integer(tokens, label);
		if (num <= 0)
		{
			throw new InvalidDataException("Invalid Conquest 115 positive field: " + label);
		}
		return num;
	}

	internal static int Number(PvfToken token)
	{
		if (!token.IsInteger)
		{
			throw new InvalidDataException("Expected integer token in Conquest 115");
		}
		return token.Bits;
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Castle of the Apostate catalog: " + detail);
	}
}

internal static class PvfCompiledTableHelpers
{
	public static int Number(PvfCompiledCell cell)
	{
		uint tag = cell.Tag;
		if (tag - 4 <= 1)
		{
			double? number = cell.Number;
			if (number.HasValue)
			{
				double valueOrDefault = number.GetValueOrDefault();
				if (double.IsFinite(valueOrDefault) && valueOrDefault == Math.Truncate(valueOrDefault))
				{
					return checked((int)valueOrDefault);
				}
			}
		}
		throw new InvalidDataException($"Expected integer cell in compiled table, got tag={cell.Tag}");
	}

	public static string Text(PvfCompiledCell cell)
	{
		return cell.Text ?? throw new InvalidDataException($"Expected text cell in compiled table, got tag={cell.Tag}");
	}

	public static PvfCompiledRecord? TryField(PvfCompiledTable table, long parent, string name)
	{
		return table.Records.FirstOrDefault((PvfCompiledRecord r) => r.Parent == parent && r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
	}

	public static PvfCompiledRecord Field(PvfCompiledTable table, long parent, string name)
	{
		return TryField(table, parent, name) ?? throw new InvalidDataException("Missing " + name + " in " + table.Path);
	}

	public static IEnumerable<PvfCompiledRecord> Children(PvfCompiledTable table, long parent, string name)
	{
		return table.Records.Where((PvfCompiledRecord r) => r.Parent == parent && r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
	}

	public static int? OptionalInt(PvfCompiledTable table, long parent, string name)
	{
		PvfCompiledRecord pvfCompiledRecord = TryField(table, parent, name);
		if ((object)pvfCompiledRecord != null)
		{
			PvfCompiledCell[] cells = pvfCompiledRecord.Cells;
			if (cells != null && cells.Length >= 1)
			{
				return Number(pvfCompiledRecord.Cells[0]);
			}
		}
		return null;
	}

	public static int PositiveInt(PvfCompiledTable table, long parent, string name)
	{
		int num = Number(Field(table, parent, name).Cells[0]);
		if (num <= 0)
		{
			throw new InvalidDataException("Expected positive integer for " + name + " in " + table.Path);
		}
		return num;
	}

	public static int[] Integers(PvfCompiledTable table, long parent, string name)
	{
		return Field(table, parent, name).Cells.Select(Number).ToArray();
	}

	public static PvfLegionCatalog.Area ReadArea(PvfCompiledTable table, long parent, string name)
	{
		int[] array = Integers(table, parent, name);
		if (array.Length != 4 || array[0] <= 0 || array[1] < 0 || array[2] < 0 || array[3] < 0)
		{
			throw new InvalidDataException("Invalid area " + name + " in " + table.Path);
		}
		return new PvfLegionCatalog.Area(array[0], array[1], array[2], array[3]);
	}
}

public sealed class PvfConquest115DropPool
{
	public sealed record EquipmentCandidate(uint Item, int Weight, int Group);

	public sealed record FixedItem(uint Item, uint Count);

	public int[] Groups { get; }

	public EquipmentCandidate[] Equipment { get; }

	public FixedItem[] NormalFixed { get; }

	public FixedItem[] MatchingFixed { get; }

	public FixedItem? TingReward { get; }

	public FixedItem? MonsterPiece { get; }

	public PvfBoosterTable.Group[] TingRewardGroups { get; }

	public PvfBoosterTable.Group[] MonsterPieceGroups { get; }

	public PvfConquest115DropPool(IReadOnlyList<PvfToken> dungeonTokens, PvfCompiledTable ctp, IReadOnlyList<PvfToken> dropTableTokens, Func<uint, PvfContentRecord?> findEquipment, Func<uint, PvfContentRecord?> findStackable, bool requireHighestEquipmentLevel = false)
	{
		IReadOnlyList<PvfToken> tokens = PvfSpecialFields.Blocks(dungeonTokens, "difficulty dropitem group list").Single();
		int[] source = ParseNormalGroupIndices(PvfSpecialFields.Integers(PvfSpecialFields.Blocks(tokens, "group info").Single(), "normal group index"));
		Groups = source.Distinct().ToArray();
		if (Groups.Length == 0 || Groups.Any((int g) => g <= 0))
		{
			throw new InvalidDataException("Conquest 115 drop pool requires normal group indices");
		}
		ILookup<int, IReadOnlyList<PvfToken>> lookup = PvfSpecialFields.Blocks(dropTableTokens, "table").ToLookup((IReadOnlyList<PvfToken> t) => PvfSpecialFields.Integer(t, "group"));
		List<EquipmentCandidate> list = new List<EquipmentCandidate>();
		int[] groups = Groups;
		foreach (int num2 in groups)
		{
			IReadOnlyList<PvfToken>[] array = lookup[num2].ToArray();
			if (array.Length == 0)
			{
				continue;
			}
			int[] array2 = ReadPoolRows(array, "smart drop item");
			if (array2.Length == 0)
			{
				array2 = ReadPoolRows(array, "drop item");
			}
			foreach (int[] item in array2.Chunk(2))
			{
				if (item.Length == 2 && item[0] > 0 && item[1] > 0 && findEquipment((uint)item[0]) != null)
				{
					list.Add(new EquipmentCandidate((uint)item[0], item[1], num2));
				}
			}
		}
		if (requireHighestEquipmentLevel && list.Count > 0)
		{
			list = FilterHighestEquipmentLevel(list, findEquipment);
		}
		Equipment = list.ToArray();
		IReadOnlyList<PvfToken>[] customGroups = PvfSpecialFields.Blocks(tokens, "custom group info").ToArray();
		NormalFixed = ParseCustomFixedItems(customGroups, "normal", findStackable);
		MatchingFixed = ParseCustomFixedItems(customGroups, "matching", findStackable);
		if (MatchingFixed.Length == 0)
		{
			MatchingFixed = NormalFixed;
		}
		TingReward = ParseTingReward(ctp, findStackable);
		int? num3 = PvfCompiledTableHelpers.OptionalInt(ctp, -1L, "[monster piece reward]");
		MonsterPiece = ((num3.HasValue && num3.GetValueOrDefault() > 0 && findStackable((uint)num3.Value) != null) ? new FixedItem((uint)num3.Value, 1u) : null);
		TingRewardGroups = ReadBoosterGroups(TingReward, findStackable);
		MonsterPieceGroups = ReadBoosterGroups(MonsterPiece, findStackable);
	}

	public PvfConquest115DropPool(IReadOnlyList<PvfToken> dungeonTokens, IReadOnlyList<PvfToken> cosTokens, IReadOnlyList<PvfToken> dropTableTokens, Func<uint, PvfContentRecord?> findEquipment, Func<uint, PvfContentRecord?> findStackable, bool requireHighestEquipmentLevel = false)
	{
		IReadOnlyList<PvfToken> tokens = PvfSpecialFields.Blocks(dungeonTokens, "difficulty dropitem group list").Single();
		int[] source = ParseNormalGroupIndices(PvfSpecialFields.Integers(PvfSpecialFields.Blocks(tokens, "group info").Single(), "normal group index"));
		Groups = source.Distinct().ToArray();
		if (Groups.Length == 0 || Groups.Any((int g) => g <= 0))
		{
			throw new InvalidDataException("Conquest 115 drop pool requires normal group indices");
		}
		ILookup<int, IReadOnlyList<PvfToken>> lookup = PvfSpecialFields.Blocks(dropTableTokens, "table").ToLookup((IReadOnlyList<PvfToken> t) => PvfSpecialFields.Integer(t, "group"));
		List<EquipmentCandidate> list = new List<EquipmentCandidate>();
		int[] groups = Groups;
		foreach (int num2 in groups)
		{
			IReadOnlyList<PvfToken>[] array = lookup[num2].ToArray();
			if (array.Length == 0)
			{
				continue;
			}
			int[] array2 = ReadPoolRows(array, "smart drop item");
			if (array2.Length == 0)
			{
				array2 = ReadPoolRows(array, "drop item");
			}
			foreach (int[] item in array2.Chunk(2))
			{
				if (item.Length == 2 && item[0] > 0 && item[1] > 0 && findEquipment((uint)item[0]) != null)
				{
					list.Add(new EquipmentCandidate((uint)item[0], item[1], num2));
				}
			}
		}
		if (requireHighestEquipmentLevel && list.Count > 0)
		{
			list = FilterHighestEquipmentLevel(list, findEquipment);
		}
		Equipment = list.ToArray();
		IReadOnlyList<PvfToken>[] customGroups = PvfSpecialFields.Blocks(tokens, "custom group info").ToArray();
		NormalFixed = ParseCustomFixedItems(customGroups, "normal", findStackable);
		MatchingFixed = ParseCustomFixedItems(customGroups, "matching", findStackable);
		if (MatchingFixed.Length == 0)
		{
			MatchingFixed = NormalFixed;
		}
		TingReward = ParseTingRewardTokens(cosTokens, findStackable);
		int? num3 = PvfSpecialFields.OptionalInteger(cosTokens, "monster piece reward");
		MonsterPiece = ((num3.HasValue && num3.GetValueOrDefault() > 0 && findStackable((uint)num3.Value) != null) ? new FixedItem((uint)num3.Value, 1u) : null);
		TingRewardGroups = ReadBoosterGroups(TingReward, findStackable);
		MonsterPieceGroups = ReadBoosterGroups(MonsterPiece, findStackable);
	}

	public PvfContentRewardRecipe.Selection[] Roll(Random random, bool isMatching, int equipmentCount = 2)
	{
		List<PvfContentRewardRecipe.Selection> list = new List<PvfContentRewardRecipe.Selection>();
		if (Equipment.Length != 0 && equipmentCount > 0)
		{
			long maxValue = ((IEnumerable<EquipmentCandidate>)Equipment).Sum((Func<EquipmentCandidate, long>)((EquipmentCandidate e) => e.Weight));
			for (int num = 0; num < equipmentCount; num++)
			{
				long ticket = random.NextInt64(maxValue);
				EquipmentCandidate equipmentCandidate = Equipment.First((EquipmentCandidate e) => (ticket -= e.Weight) < 0);
				list.Add(new PvfContentRewardRecipe.Selection(equipmentCandidate.Item, 1u, null));
			}
		}
		FixedItem[] array = (isMatching ? MatchingFixed : NormalFixed);
		foreach (FixedItem fixedItem in array)
		{
			list.Add(new PvfContentRewardRecipe.Selection(fixedItem.Item, fixedItem.Count, null));
		}
		FixedItem tingReward = TingReward;
		if ((object)tingReward != null)
		{
			AppendOpenedBox(list, random, tingReward, TingRewardGroups);
		}
		FixedItem monsterPiece = MonsterPiece;
		if ((object)monsterPiece != null)
		{
			AppendOpenedBox(list, random, monsterPiece, MonsterPieceGroups);
		}
		return list.ToArray();
	}

	// 两个固定礼盒不直接发放：服务器按礼盒 booster 表开奖，把开出的道具（虚拟智能掉落盒由
	// ResolveSelections 的载体展开变成实际装备）追加在 [normal group index] 抽出的装备之后。
	private const uint BoosterFailureDummy = 10330673u;

	private static void AppendOpenedBox(List<PvfContentRewardRecipe.Selection> list, Random random, FixedItem box, PvfBoosterTable.Group[] groups)
	{
		if (groups.Length == 0)
		{
			list.Add(new PvfContentRewardRecipe.Selection(box.Item, box.Count, null));
			return;
		}
		for (int i = 0; i < box.Count; i++)
		{
			foreach (PvfBoosterTable.Group group in groups)
			{
				long total = 0L;
				foreach (PvfBoosterTable.Candidate candidate in group.Candidates)
				{
					total += candidate.Weight;
				}
				for (int draw = 0; draw < group.Draws; draw++)
				{
					if (total <= 0)
					{
						break;
					}
					long ticket = random.NextInt64(total);
					PvfBoosterTable.Candidate? picked = null;
					foreach (PvfBoosterTable.Candidate candidate2 in group.Candidates)
					{
						if (ticket < candidate2.Weight)
						{
							picked = candidate2;
							break;
						}
						ticket -= candidate2.Weight;
					}
					if (picked == null || picked.Item == 0 || picked.Item == BoosterFailureDummy)
					{
						continue;
					}
					list.Add(new PvfContentRewardRecipe.Selection(picked.Item, picked.Quantity, null));
				}
			}
		}
	}

	private static PvfBoosterTable.Group[] ReadBoosterGroups(FixedItem? box, Func<uint, PvfContentRecord?> findStackable)
	{
		if (box == null)
		{
			return Array.Empty<PvfBoosterTable.Group>();
		}
		PvfContentRecord record = findStackable(box.Item);
		if (record == null)
		{
			return Array.Empty<PvfBoosterTable.Group>();
		}
		try
		{
			return PvfBoosterTable.Read(record, null, allowEmpty: true);
		}
		catch (InvalidDataException)
		{
			return Array.Empty<PvfBoosterTable.Group>();
		}
	}

	private static List<EquipmentCandidate> FilterHighestEquipmentLevel(List<EquipmentCandidate> list, Func<uint, PvfContentRecord?> findEquipment)
	{
		// 掉落组里混有低等级/过期的旧装备组（如 Lv100 的 816 件旧换装，权重 300），
		// 会按权重淹没当前等级装备。这里只保留当前等级最高的那一档装备。
		Dictionary<uint, int> dictionary2 = new Dictionary<uint, int>();
		int num4 = int.MinValue;
		foreach (EquipmentCandidate equipmentCandidate in list)
		{
			if (!dictionary2.TryGetValue(equipmentCandidate.Item, out int value2))
			{
				value2 = (dictionary2[equipmentCandidate.Item] = EquipmentMinimumLevel(findEquipment(equipmentCandidate.Item)));
			}
			if (value2 > num4)
			{
				num4 = value2;
			}
		}
		return list.Where((EquipmentCandidate c) => dictionary2[c.Item] >= num4).ToList();
	}

	private static int EquipmentMinimumLevel(PvfContentRecord? record)
	{
		if (record == null || !record.Sections.TryGetProperty("[minimum level]", out JsonElement value) || value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0)
		{
			return -1;
		}
		JsonElement jsonElement = value[0];
		if (jsonElement.ValueKind != JsonValueKind.Array || jsonElement.GetArrayLength() == 0 || jsonElement[0].ValueKind != JsonValueKind.Number)
		{
			return -1;
		}
		return jsonElement[0].GetInt32();
	}

	private static int[] ParseNormalGroupIndices(int[] raw)
	{
		List<int> list = new List<int>();
		int num = 0;
		while (num < raw.Length)
		{
			int num2 = raw[num++];
			if (num2 <= 0 || num2 > raw.Length - num)
			{
				throw new InvalidDataException("Conquest 115 normal group index extent invalid");
			}
			for (int i = 0; i < num2; i++)
			{
				list.Add(raw[num++]);
			}
		}
		return list.ToArray();
	}

	private static int[] ReadPoolRows(IReadOnlyList<PvfToken>[] tables, string label)
	{
		return (from t in tables
			select PvfSpecialFields.Integers(t, label) into r
			where r.Length != 0
			select r).ToArray().FirstOrDefault() ?? Array.Empty<int>();
	}

	private static FixedItem[] ParseCustomFixedItems(IReadOnlyList<PvfToken>[] customGroups, string modeName, Func<uint, PvfContentRecord?> findStackable)
	{
		IReadOnlyList<PvfToken> readOnlyList = customGroups.FirstOrDefault((IReadOnlyList<PvfToken> g) =>
		{
			IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Field(g, "contents");
			return readOnlyList2.Count == 1 && readOnlyList2[0].Text != null && readOnlyList2[0].Text.Equals(modeName, StringComparison.OrdinalIgnoreCase);
		});
		if (readOnlyList == null)
		{
			return Array.Empty<FixedItem>();
		}
		int[] array = PvfSpecialFields.Integers(readOnlyList, "item index");
		List<FixedItem> list = new List<FixedItem>();
		for (int num = 0; num < readOnlyList.Count; num++)
		{
			if (readOnlyList[num].Kind != 3 || !readOnlyList[num].Label.Equals("reward multiple info", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			List<int> list2 = new List<int>();
			for (int num2 = num + 1; num2 < readOnlyList.Count && readOnlyList[num2].Kind != 3; num2++)
			{
				if (readOnlyList[num2].IsInteger)
				{
					list2.Add(readOnlyList[num2].Bits);
				}
			}
			checked
			{
				if (list2.Count >= 2 && list2[0] >= 0 && list2[0] < array.Length && list2[1] > 0)
				{
					uint num3 = (uint)array[list2[0]];
					PvfContentRecord pvfContentRecord = findStackable(num3);
					if (pvfContentRecord != null && !Cn110VirtualItemRemediation.IsWorldMapRewardPreview(pvfContentRecord))
					{
						list.Add(new FixedItem(num3, (uint)list2[1]));
					}
				}
			}
		}
		return list.ToArray();
	}

	private static FixedItem? ParseTingRewardTokens(IReadOnlyList<PvfToken> cosTokens, Func<uint, PvfContentRecord?> findStackable)
	{
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Blocks(cosTokens, "ting reward data").FirstOrDefault();
		if (readOnlyList == null)
		{
			return null;
		}
		for (int i = 0; i + 3 < readOnlyList.Count; i += 4)
		{
			string? text = readOnlyList[i].Text;
			if (text == null || !text.Equals("normal", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			string? text2 = readOnlyList[i + 1].Text;
			if (text2 != null && text2.Equals("basic", StringComparison.OrdinalIgnoreCase) && readOnlyList[i + 2].IsInteger && readOnlyList[i + 3].IsInteger)
			{
				int bits = readOnlyList[i + 2].Bits;
				int bits2 = readOnlyList[i + 3].Bits;
				if (bits > 0 && bits2 > 0 && findStackable((uint)bits) != null)
				{
					return checked(new FixedItem((uint)bits, (uint)bits2));
				}
			}
		}
		return null;
	}

	private static FixedItem? ParseTingReward(PvfCompiledTable ctp, Func<uint, PvfContentRecord?> findStackable)
	{
		PvfCompiledRecord pvfCompiledRecord = PvfCompiledTableHelpers.TryField(ctp, -1L, "[ting reward data]");
		if (pvfCompiledRecord == null)
		{
			return null;
		}
		PvfCompiledCell[] cells = pvfCompiledRecord.Cells;
		for (int i = 0; i + 3 < cells.Length; i += 4)
		{
			string? text = cells[i].Text;
			if (text == null || !text.Equals("normal", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			string? text2 = cells[i + 1].Text;
			if (text2 != null && text2.Equals("basic", StringComparison.OrdinalIgnoreCase))
			{
				int num = PvfCompiledTableHelpers.Number(cells[i + 2]);
				int num2 = PvfCompiledTableHelpers.Number(cells[i + 3]);
				if (num > 0 && num2 > 0 && findStackable((uint)num) != null)
				{
					return checked(new FixedItem((uint)num, (uint)num2));
				}
			}
		}
		return null;
	}
}

public sealed class PvfDreamTowerCatalog
{
	public sealed record MilestoneReward(int ProgressPercent, uint MonsterId, int MonsterPercent, uint ItemId, uint Count);

	public sealed record FloorInfo(int Level, long Score, int DungeonId, string DungeonPath, int TimeLimitSeconds, int CoinPenaltySeconds, uint[] BossMonsters, MilestoneReward[] Milestones);

	public const string Path = "contents/2025/memoryoffeat/etc/main.cos";

	public const int ChannelType = 100;

	public int MinimumLevel { get; }

	public int BasisLevel { get; }

	public int RequiredFame { get; }

	public int Capacity { get; }

	public int Fatigue { get; }

	public int StartSeconds { get; }

	public int RewardSeconds { get; }

	public int DisconnectSeconds { get; }

	public PvfLegionCatalog.Area Recruiting { get; }

	public PvfLegionCatalog.Area Waiting { get; }

	public FloorInfo[] Floors { get; }

	public string RulesHash { get; }

	public PvfDreamTowerCatalog(Func<string, IReadOnlyList<PvfToken>> read, IReadOnlyDictionary<int, string> dungeons)
	{
		IReadOnlyList<PvfToken> tokens = read("contents/2025/memoryoffeat/etc/main.cos");
		MinimumLevel = PvfSpecialFields.OptionalInteger(tokens, "recommand level for client") ?? 110;
		Fatigue = PvfSpecialFields.OptionalInteger(tokens, "need fatigue").GetValueOrDefault();
		Capacity = PvfSpecialFields.OptionalInteger(tokens, "member limit for client") ?? 4;
		StartSeconds = PvfSpecialFields.OptionalInteger(tokens, "start time") ?? 3;
		RewardSeconds = Math.Max(0, PvfSpecialFields.OptionalInteger(tokens, "reward time").GetValueOrDefault());
		DisconnectSeconds = PvfSpecialFields.OptionalInteger(tokens, "disconnect wait time") ?? 300;
		Recruiting = ReadArea(tokens, "recruiting area");
		Waiting = ReadArea(tokens, "party waiting area");
		int[] array = PvfSpecialFields.Integers(tokens, "limit info");
		IReadOnlyList<PvfToken> tokens2 = PvfSpecialFields.Blocks(tokens, "reward info").Single();
		List<FloorInfo> list = new List<FloorInfo>();
		foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(tokens2, "info"))
		{
			int num = PvfApostateCastleCatalog.PositiveToken(item, "level");
			int num2 = PvfApostateCastleCatalog.PositiveToken(item, "score");
			int num3 = PvfApostateCastleCatalog.PositiveToken(item, "dungeon index");
			if (!dungeons.TryGetValue(num3, out string value))
			{
				throw Bad("missing dungeon path " + num3);
			}
			int num4 = (num - 1) * 2;
			int timeLimitSeconds = ((num4 + 1 < array.Length && array[num4] > 0) ? array[num4] : 240);
			int coinPenaltySeconds = ((num4 + 1 < array.Length && array[num4 + 1] > 0) ? array[num4 + 1] : 20);
			uint[] array2 = (from id in PvfSpecialFields.Integers(item, "boss monster index")
				where id > 0
				select (uint)id).ToArray();
			if (array2.Length == 0)
			{
				throw Bad("missing boss monsters for floor " + num);
			}
			int[] array3 = PvfSpecialFields.Integers(item, "rewards");
			List<MilestoneReward> list2 = new List<MilestoneReward>();
			for (int num5 = 0; num5 + 4 < array3.Length; num5 += 5)
			{
				if (array3[num5] > 0 && array3[num5 + 3] > 0 && array3[num5 + 4] > 0)
				{
					checked
					{
						list2.Add(new MilestoneReward(array3[num5], (uint)array3[num5 + 1], array3[unchecked(num5 + 2)], (uint)array3[num5 + 3], (uint)array3[num5 + 4]));
					}
				}
			}
			list.Add(new FloorInfo(num, num2, num3, value.Replace('\\', '/'), timeLimitSeconds, coinPenaltySeconds, array2, list2.ToArray()));
		}
		if (list.Count == 0)
		{
			throw Bad("empty dream tower floors");
		}
		Floors = list.OrderBy((FloorInfo f) => f.Level).ToArray();
		IReadOnlyList<PvfToken> tokens3 = read(Floors[0].DungeonPath);
		BasisLevel = PvfApostateCastleCatalog.PositiveToken(tokens3, "basis level");
		IReadOnlyList<PvfToken> readOnlyList = read("etc/dungeonetc/antievilinfo.etc");
		int num6 = PvfApostateCastleCatalog.ReadRequiredFame(readOnlyList, Floors[0].DungeonId);
		if (num6 <= 0)
		{
			IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Blocks(readOnlyList, "specific info").FirstOrDefault((IReadOnlyList<PvfToken> r) => PvfSpecialFields.OptionalInteger(r, "channel kind") == 100);
			num6 = ((readOnlyList2 != null) ? PvfSpecialFields.OptionalInteger(readOnlyList2, "channel enter min fame").GetValueOrDefault() : 0);
		}
		RequiredFame = Math.Max(0, num6);
		RulesHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			Floors = Floors.Select((FloorInfo f) => new { f.Level, f.DungeonId, f.Score }).ToArray()
		})));
	}

	public FloorInfo FloorByLevel(int level)
	{
		return Floors.FirstOrDefault((FloorInfo f) => f.Level == level) ?? Floors[0];
	}

	public FloorInfo? FloorByDungeon(int dungeonId)
	{
		return Floors.FirstOrDefault((FloorInfo f) => f.DungeonId == dungeonId);
	}

	private static PvfLegionCatalog.Area ReadArea(IReadOnlyList<PvfToken> tokens, string label)
	{
		int[] array = PvfSpecialFields.Integers(tokens, label);
		if (array.Length != 4 || array[0] <= 0 || array[1] < 0 || array[2] < 0 || array[3] < 0)
		{
			throw Bad("invalid area " + label);
		}
		return new PvfLegionCatalog.Area(array[0], array[1], array[2], array[3]);
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Dream Tower catalog: " + detail);
	}
}

public sealed class PvfEmberResistanceCatalog
{
	public sealed record RouteGroup(int GroupId, int Weight, int[] Dungeons, int? BonusDungeon);

	public sealed record AugmentCard(int Index, int Grade, int DuplicateLimit, int RoleType);

	public const string MainPath = "contents/2026/defianceofafterglow/etc/main.ctp";

	public const string AugmentPath = "contents/2026/defianceofafterglow/etc/augment.ctp";

	public const int ChannelType = 130;

	public const string ChannelToken = "[defOfAfterGlow]";

	public int CounterDungeon { get; }

	public int SingleDungeonGroupId { get; }

	public int MinimumLevel { get; }

	public int BasisLevel { get; }

	public int RequiredFame { get; }

	public int Capacity { get; }

	public int Fatigue { get; }

	public int TimeLimitSeconds { get; }

	public int StartSeconds { get; }

	public int RewardSeconds { get; }

	public int DisconnectSeconds { get; }

	public int WeeklyEntries { get; }

	public int CoinLimit { get; }

	public int CardSelectSeconds { get; }

	public uint CsItemIndex { get; }

	public uint BoosterRewardItemIndex { get; }

	public uint DefaultRewardMultiplier { get; }

	public PvfLegionCatalog.Area Recruiting { get; }

	public PvfLegionCatalog.Area Waiting { get; }

	public RouteGroup[] RouteGroups { get; }

	public IReadOnlyDictionary<int, string> DungeonPaths { get; }

	public AugmentCard[] AugmentCards { get; }

	public IReadOnlyDictionary<int, int> GradeWeights { get; }

	public string RulesHash { get; }

	public PvfEmberResistanceCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, PvfCompiledTable> readTable, IReadOnlyDictionary<int, string> dungeons)
	{
		PvfCompiledTable pvfCompiledTable = readTable("contents/2026/defianceofafterglow/etc/main.ctp");
		PvfCompiledTable pvfCompiledTable2 = readTable("contents/2026/defianceofafterglow/etc/augment.ctp");
		CounterDungeon = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[incount dungeon index]");
		SingleDungeonGroupId = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable, -1L, "[dungeon incount single dungeon group]") ?? 12;
		MinimumLevel = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable, -1L, "[recommand level for client]") ?? 115;
		Fatigue = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable, -1L, "[need fatigue]").GetValueOrDefault();
		Capacity = Math.Max(4, PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable, -1L, "[min party member count direct start]") ?? 4);
		TimeLimitSeconds = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[dungeon clear limit time]");
		StartSeconds = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[start time]");
		RewardSeconds = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable, -1L, "[reward time]") ?? 3;
		DisconnectSeconds = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[disconnect wait time]");
		WeeklyEntries = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[weekly max dungeon incount]");
		CoinLimit = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable, -1L, "[coin limit]").GetValueOrDefault();
		CardSelectSeconds = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable, -1L, "[select card time limit]") ?? 35;
		PvfCompiledRecord pvfCompiledRecord2;
		List<RouteGroup> list;
		Dictionary<int, string> dictionary;
		checked
		{
			CsItemIndex = (uint)(PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable, -1L, "[cs item index]") ?? 10424634);
			BoosterRewardItemIndex = (uint)(PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable, -1L, "[booster reward item index]") ?? 10424520);
			PvfCompiledRecord pvfCompiledRecord = PvfCompiledTableHelpers.TryField(pvfCompiledTable, -1L, "[reward multiplier]");
			int[] array = (((object)pvfCompiledRecord != null) ? pvfCompiledRecord.Cells.Select(PvfCompiledTableHelpers.Number).ToArray() : new int[2] { 1, 5 });
			DefaultRewardMultiplier = (uint)((array.Length < 1 || array[0] <= 0) ? 1 : array[0]);
			Recruiting = PvfCompiledTableHelpers.ReadArea(pvfCompiledTable, -1L, "[recruiting area]");
			Waiting = PvfCompiledTableHelpers.ReadArea(pvfCompiledTable, -1L, "[party waiting area]");
			pvfCompiledRecord2 = PvfCompiledTableHelpers.Field(pvfCompiledTable, -1L, "[dungeon group]");
			list = new List<RouteGroup>();
			dictionary = new Dictionary<int, string>();
		}
		foreach (PvfCompiledRecord item in PvfCompiledTableHelpers.Children(pvfCompiledTable, pvfCompiledRecord2.Index, "[group]"))
		{
			int num = PvfCompiledTableHelpers.Number(item.Cells[0]);
			int weight = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, item.Index, "[ratio]");
			int[] array2 = PvfCompiledTableHelpers.Integers(pvfCompiledTable, item.Index, "[dungeon]");
			if (array2.Length < 4 || array2.Length > 6)
			{
				throw Bad($"group {num} dungeon count {array2.Length}");
			}
			int? bonusDungeon = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable, item.Index, "[bonus dungeon]");
			int[] array3 = array2;
			for (int i = 0; i < array3.Length; i++)
			{
				int num2 = array3[i];
				if (!dictionary.ContainsKey(num2))
				{
					int key = num2;
					if (!dungeons.TryGetValue(num2, out string value))
					{
						throw Bad("missing dungeon path " + num2);
					}
					dictionary[key] = value.Replace('\\', '/');
				}
			}
			list.Add(new RouteGroup(num, weight, array2, bonusDungeon));
		}
		if (list.Count == 0)
		{
			throw Bad("empty dungeon groups");
		}
		RouteGroups = list.ToArray();
		DungeonPaths = dictionary;
		IReadOnlyList<PvfToken> tokens = read(dictionary[CounterDungeon]);
		BasisLevel = PvfApostateCastleCatalog.PositiveToken(tokens, "basis level");
		IReadOnlyList<PvfToken> readOnlyList = read("etc/dungeonetc/antievilinfo.etc");
		int num3 = PvfApostateCastleCatalog.ReadRequiredFame(readOnlyList, CounterDungeon);
		if (num3 <= 0)
		{
			IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Blocks(readOnlyList, "specific info").FirstOrDefault((IReadOnlyList<PvfToken> r) => PvfSpecialFields.OptionalInteger(r, "channel kind") == 130);
			num3 = ((readOnlyList2 != null) ? PvfSpecialFields.OptionalInteger(readOnlyList2, "channel enter min fame").GetValueOrDefault() : 0);
		}
		RequiredFame = ((num3 > 0) ? num3 : 98455);
		Dictionary<int, int> dictionary2 = new Dictionary<int, int>();
		PvfCompiledRecord pvfCompiledRecord3 = PvfCompiledTableHelpers.TryField(pvfCompiledTable2, -1L, "[default probability by card grade]");
		if ((object)pvfCompiledRecord3 != null)
		{
			int[] array4 = pvfCompiledRecord3.Cells.Select(PvfCompiledTableHelpers.Number).ToArray();
			for (int num4 = 0; num4 + 1 < array4.Length; num4 += 2)
			{
				dictionary2[array4[num4]] = Math.Max(1, array4[num4 + 1]);
			}
		}
		if (dictionary2.Count == 0)
		{
			dictionary2[0] = 10;
			dictionary2[1] = 60;
			dictionary2[2] = 30;
		}
		GradeWeights = dictionary2;
		List<AugmentCard> list2 = new List<AugmentCard>();
		PvfCompiledRecord pvfCompiledRecord4 = PvfCompiledTableHelpers.TryField(pvfCompiledTable2, -1L, "[augment list]");
		if ((object)pvfCompiledRecord4 != null)
		{
			foreach (PvfCompiledRecord item2 in PvfCompiledTableHelpers.Children(pvfCompiledTable2, pvfCompiledRecord4.Index, "[augment]"))
			{
				int num5 = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable2, item2.Index, "[index]") ?? (-1);
				if (num5 >= 0 && num5 <= 32767)
				{
					int grade = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable2, item2.Index, "[grade]") ?? 1;
					int val = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable2, item2.Index, "[duplicate]") ?? 1;
					int valueOrDefault = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable2, item2.Index, "[roletype]").GetValueOrDefault();
					list2.Add(new AugmentCard(num5, grade, Math.Max(1, val), valueOrDefault));
				}
			}
		}
		if (list2.Count < 3)
		{
			throw Bad("insufficient augment cards in augment.ctp");
		}
		AugmentCards = list2.ToArray();
		RulesHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			Main = pvfCompiledTable.Sha256,
			Augment = pvfCompiledTable2.Sha256,
			Groups = RouteGroups.Select((RouteGroup g) => g.GroupId).ToArray()
		})));
	}

	public RouteGroup PickRoute(Random random)
	{
		long maxValue = ((IEnumerable<RouteGroup>)RouteGroups).Sum((Func<RouteGroup, long>)((RouteGroup g) => Math.Max(1, g.Weight)));
		long num = random.NextInt64(maxValue);
		RouteGroup[] routeGroups = RouteGroups;
		foreach (RouteGroup routeGroup in routeGroups)
		{
			num -= Math.Max(1, routeGroup.Weight);
			if (num < 0)
			{
				return routeGroup;
			}
		}
		return RouteGroups[0];
	}

	public short[] RollCandidateCards(Random random, IReadOnlyCollection<short> alreadySelected, IReadOnlyCollection<short>? avoid = null)
	{
		Dictionary<short, int> counts = new Dictionary<short, int>();
		foreach (short item in alreadySelected)
		{
			if (item >= 0)
			{
				counts[item] = ((!counts.TryGetValue(item, out var value)) ? 1 : (value + 1));
			}
		}
		List<AugmentCard> list = AugmentCards.Where((AugmentCard c) => (!counts.TryGetValue((short)c.Index, out var value3) || value3 < c.DuplicateLimit) && (avoid == null || !avoid.Contains((short)c.Index))).ToList();
		if (list.Count < 3)
		{
			list = AugmentCards.ToList();
		}
		short[] array = new short[3];
		for (int num = 0; num < 3; num++)
		{
			long val = ((IEnumerable<AugmentCard>)list).Sum((Func<AugmentCard, long>)((AugmentCard c) => GradeWeights.TryGetValue(c.Grade, out var value3) ? value3 : 10));
			long num2 = random.NextInt64(Math.Max(1L, val));
			int index = 0;
			for (int num3 = 0; num3 < list.Count; num3++)
			{
				num2 -= (GradeWeights.TryGetValue(list[num3].Grade, out var value2) ? value2 : 10);
				if (num2 < 0)
				{
					index = num3;
					break;
				}
			}
			array[num] = checked((short)list[index].Index);
			if (list.Count > 1)
			{
				list.RemoveAt(index);
			}
		}
		return array;
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Ember Resistance catalog: " + detail);
	}
}

public sealed class PvfFinalTrialCatalog
{
	public sealed record BossInfo(string Type, uint MonsterId, byte Grade);

	public sealed record TrialOption(int Index, int Weight, int TimeoutSeconds, string BuffType, bool VerySpecial);

	public const string Path = "contents/2026/thefinaltrial/etc/thefinaltrial.ctp";

	public const int ChannelType = 122;

	public const string ChannelToken = "[the_final_trial]";

	public int[] FloorDungeons { get; }

	public string[] FloorDungeonPaths { get; }

	public int CounterDungeon { get; }

	public int MinimumLevel { get; }

	public int BasisLevel { get; }

	public int RequiredFame { get; }

	public int Capacity { get; }

	public int Fatigue { get; }

	public int TimeLimitSeconds { get; }

	public int StartSeconds { get; }

	public int RewardSeconds { get; }

	public int DisconnectSeconds { get; }

	public int WeeklyEntries { get; }

	public int WeeklyRewards { get; }

	public int CoinLimit { get; }

	public int MinCoinLimit { get; }

	public int CoinCorrectionCount { get; }

	public PvfLegionCatalog.Area Recruiting { get; }

	public PvfLegionCatalog.Area Waiting { get; }

	public IReadOnlyDictionary<string, BossInfo> BossesByType { get; }

	public BossInfo[][] Rotations { get; }

	public TrialOption[] NormalTrials { get; }

	public TrialOption[] SpecialTrials { get; }

	public PvfConquest115DropPool Drops { get; }

	public string RulesHash { get; }

	public PvfFinalTrialCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, PvfCompiledTable> readTable, IReadOnlyDictionary<int, string> dungeons, Func<uint, PvfContentRecord?> findEquipment, Func<uint, PvfContentRecord?> findStackable)
	{
		PvfCompiledTable pvfCompiledTable = readTable("contents/2026/thefinaltrial/etc/thefinaltrial.ctp");
		PvfCompiledCell[] cells = PvfCompiledTableHelpers.Field(pvfCompiledTable, -1L, "[DUNGEONS]").Cells;
		Dictionary<string, int> floorsByTag = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
		for (int i = 0; i + 1 < cells.Length; i += 2)
		{
			floorsByTag[PvfCompiledTableHelpers.Text(cells[i])] = PvfCompiledTableHelpers.Number(cells[i + 1]);
		}
		string[] source = new string[5] { "0f", "1f", "2f", "3f", "4f" };
		FloorDungeons = source.Select((string tag) =>
		{
			if (!floorsByTag.TryGetValue(tag, out var value))
			{
				throw Bad("missing floor " + tag);
			}
			return value;
		}).ToArray();
		FloorDungeonPaths = FloorDungeons.Select((int d) =>
		{
			if (!dungeons.TryGetValue(d, out string value))
			{
				throw Bad("missing dgn path " + d);
			}
			return value.Replace('\\', '/');
		}).ToArray();
		IReadOnlyList<PvfToken> readOnlyList = read(FloorDungeonPaths[4]);
		CounterDungeon = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[incount dungeon index]");
		if (CounterDungeon != FloorDungeons[4])
		{
			throw Bad("incount dungeon mismatch");
		}
		MinimumLevel = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "minimum required level");
		BasisLevel = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "basis level");
		RequiredFame = PvfApostateCastleCatalog.ReadRequiredFame(read("etc/dungeonetc/antievilinfo.etc"), CounterDungeon);
		Capacity = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[member limit for client]");
		Fatigue = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[need fatigue]");
		TimeLimitSeconds = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[dungeon clear limit time]");
		StartSeconds = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[start time]");
		RewardSeconds = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable, -1L, "[reward time]") ?? 2;
		DisconnectSeconds = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[disconnect wait time]");
		WeeklyEntries = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[weekly max dungeon incount]");
		WeeklyRewards = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[weekly max reward count]");
		CoinLimit = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[coin limit]");
		MinCoinLimit = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable, -1L, "[MIN COIN LIMIT]") ?? 2;
		CoinCorrectionCount = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable, -1L, "[coin correction count]") ?? 2;
		Recruiting = PvfCompiledTableHelpers.ReadArea(pvfCompiledTable, -1L, "[recruiting area]");
		Waiting = PvfCompiledTableHelpers.ReadArea(pvfCompiledTable, -1L, "[party waiting area]");
		PvfCompiledRecord pvfCompiledRecord = PvfCompiledTableHelpers.Field(pvfCompiledTable, -1L, "[BOSS INFO]");
		Dictionary<string, BossInfo> bosses = new Dictionary<string, BossInfo>(StringComparer.OrdinalIgnoreCase);
		foreach (PvfCompiledRecord item2 in PvfCompiledTableHelpers.Children(pvfCompiledTable, pvfCompiledRecord.Index, "[INFO]"))
		{
			string text = PvfCompiledTableHelpers.Text(PvfCompiledTableHelpers.Field(pvfCompiledTable, item2.Index, "[TYPE]").Cells[0]);
			int[] array = PvfCompiledTableHelpers.Integers(pvfCompiledTable, item2.Index, "[MONSTERS]");
			if (array.Length < 2 || array[0] <= 0)
			{
				throw Bad("boss info monsters for " + text);
			}
			bosses[text] = checked(new BossInfo(text, (uint)array[0], (byte)array[1]));
		}
		BossesByType = bosses;
		PvfCompiledRecord pvfCompiledRecord2 = PvfCompiledTableHelpers.Field(pvfCompiledTable, -1L, "[BOSS ROTATION]");
		List<BossInfo[]> list = new List<BossInfo[]>();
		foreach (PvfCompiledRecord item3 in PvfCompiledTableHelpers.Children(pvfCompiledTable, pvfCompiledRecord2.Index, "[ROTATION]"))
		{
			BossInfo[] array2 = item3.Cells.Select((PvfCompiledCell c) =>
			{
				string text3 = PvfCompiledTableHelpers.Text(c);
				if (!bosses.TryGetValue(text3, out BossInfo value))
				{
					throw Bad("unknown rotation boss " + text3);
				}
				return value;
			}).ToArray();
			if (array2.Length != 4)
			{
				throw Bad("rotation must have 4 floor bosses");
			}
			list.Add(array2);
		}
		if (list.Count == 0)
		{
			throw Bad("empty boss rotations");
		}
		Rotations = list.ToArray();
		PvfCompiledRecord pvfCompiledRecord3 = PvfCompiledTableHelpers.Field(pvfCompiledTable, -1L, "[TRIAL GROUP INFO]");
		List<TrialOption> list2 = new List<TrialOption>();
		List<TrialOption> list3 = new List<TrialOption>();
		foreach (PvfCompiledRecord item4 in PvfCompiledTableHelpers.Children(pvfCompiledTable, pvfCompiledRecord3.Index, "[GROUP INFO]"))
		{
			string text2 = PvfCompiledTableHelpers.Text(PvfCompiledTableHelpers.Field(pvfCompiledTable, item4.Index, "[GROUP TYPE]").Cells[0]);
			foreach (PvfCompiledRecord item5 in PvfCompiledTableHelpers.Children(pvfCompiledTable, item4.Index, "[INFO]"))
			{
				int index = PvfCompiledTableHelpers.Number(PvfCompiledTableHelpers.Field(pvfCompiledTable, item5.Index, "[INDEX]").Cells[0]);
				int weight = PvfCompiledTableHelpers.Number(PvfCompiledTableHelpers.Field(pvfCompiledTable, item5.Index, "[RATE]").Cells[0]);
				int timeoutSeconds = PvfCompiledTableHelpers.Number(PvfCompiledTableHelpers.Field(pvfCompiledTable, item5.Index, "[DUNGEON TIME OUT SECOND]").Cells[0]);
				string buffType = PvfCompiledTableHelpers.Text(PvfCompiledTableHelpers.Field(pvfCompiledTable, item5.Index, "[BUFF TYPE]").Cells[0]);
				bool verySpecial = PvfCompiledTableHelpers.TryField(pvfCompiledTable, item5.Index, "[IS VERY SPECIAL]") != null;
				TrialOption item = new TrialOption(index, weight, timeoutSeconds, buffType, verySpecial);
				if (text2.Equals("normal", StringComparison.OrdinalIgnoreCase))
				{
					list2.Add(item);
				}
				else if (text2.Equals("special", StringComparison.OrdinalIgnoreCase))
				{
					list3.Add(item);
				}
			}
		}
		if (list2.Count == 0 || list3.Count == 0)
		{
			throw Bad("missing normal/special trial options");
		}
		NormalTrials = list2.ToArray();
		SpecialTrials = list3.ToArray();
		Drops = new PvfConquest115DropPool(readOnlyList, pvfCompiledTable, read("etc/dungeondroptablebygroup.etc"), findEquipment, findStackable, requireHighestEquipmentLevel: true);
		RulesHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			Ctp = pvfCompiledTable.Sha256,
			Dgn4f = readOnlyList.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text }).ToArray()
		})));
	}

	public int SelectRotation(Random random)
	{
		return random.Next(Rotations.Length);
	}

	public TrialOption RollSpecialTrial(Random random)
	{
		long maxValue = ((IEnumerable<TrialOption>)SpecialTrials).Sum((Func<TrialOption, long>)((TrialOption t) => Math.Max(1, t.Weight)));
		long num = random.NextInt64(maxValue);
		TrialOption[] specialTrials = SpecialTrials;
		foreach (TrialOption trialOption in specialTrials)
		{
			num -= Math.Max(1, trialOption.Weight);
			if (num < 0)
			{
				return trialOption;
			}
		}
		return SpecialTrials[0];
	}

	public TrialOption? FindTrial(int group, int index)
	{
		return group switch
		{
			0 => NormalTrials.FirstOrDefault((TrialOption t) => t.Index == index), 
			1 => SpecialTrials.FirstOrDefault((TrialOption t) => t.Index == index), 
			_ => null, 
		};
	}

	public BossInfo BossForFloor(int rotationIndex, int floor)
	{
		if (rotationIndex < 0 || rotationIndex >= Rotations.Length || floor < 1 || floor > 4)
		{
			throw new ArgumentOutOfRangeException("floor");
		}
		return Rotations[rotationIndex][floor - 1];
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Final Trial catalog: " + detail);
	}
}

public sealed class PvfMoonLakeCatalog
{
	public sealed record Position(int X, int Y);

	public const string Path = "contents/2025/moonlake/etc/moonlake.cos";

	public const int ChannelType = 101;

	public const string ChannelToken = "[moonlake]";

	public int Floor1Dungeon { get; }

	public int Floor2Dungeon { get; }

	public string Floor1DungeonPath { get; }

	public string Floor2DungeonPath { get; }

	public int CounterDungeon { get; }

	public int MinimumLevel { get; }

	public int BasisLevel { get; }

	public int RequiredFame { get; }

	public int Capacity { get; }

	public int Fatigue { get; }

	public int TimeLimitSeconds { get; }

	public int StartSeconds { get; }

	public int RewardSeconds { get; }

	public int DisconnectSeconds { get; }

	public int WeeklyEntries { get; }

	public int WeeklyRewards { get; }

	public int SoloStartCoins { get; }

	public int PartyStartCoins { get; }

	public int SingleCoinLimit { get; }

	public int PartyCoinLimit { get; }

	public int CoinCorrectionCount { get; }

	public int GatekeeperBonusCoins { get; }

	public int NeedQuestPartyJoin { get; }

	public uint ForestNamed { get; }

	public uint LakeNamed { get; }

	public uint CampNamed { get; }

	public uint DoorKeeperNamed { get; }

	public uint ZermioNamed { get; }

	public uint Floor2Boss { get; }

	public Position[] ZermioStops { get; }

	public int TroopMaxScore { get; }

	public int TroopKillScore { get; }

	public int ZermioKillTroopScore { get; }

	public int FeverMaxScore { get; }

	public int FeverKillScore { get; }

	public int Floor1MazeCount { get; }

	public PvfLegionCatalog.Area Recruiting { get; }

	public PvfLegionCatalog.Area Waiting { get; }

	public PvfConquest115DropPool Drops { get; }

	public string RulesHash { get; }

	public PvfMoonLakeCatalog(Func<string, IReadOnlyList<PvfToken>> read, IReadOnlyDictionary<int, string> dungeons, Func<uint, PvfContentRecord?> findEquipment, Func<uint, PvfContentRecord?> findStackable)
	{
		IReadOnlyList<PvfToken> readOnlyList = read("contents/2025/moonlake/etc/moonlake.cos");
		Floor1Dungeon = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "floor 1 dungeon index");
		Floor2Dungeon = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "floor 2 dungeon index");
		CounterDungeon = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "incount dungeon index");
		if (CounterDungeon != Floor2Dungeon)
		{
			throw Bad("incount dungeon mismatch");
		}
		if (!dungeons.TryGetValue(Floor1Dungeon, out string value))
		{
			throw Bad("missing 1f path");
		}
		Floor1DungeonPath = value.Replace('\\', '/');
		if (!dungeons.TryGetValue(Floor2Dungeon, out string value2))
		{
			throw Bad("missing 2f path");
		}
		Floor2DungeonPath = value2.Replace('\\', '/');
		IReadOnlyList<PvfToken> source = read(Floor1DungeonPath);
		IReadOnlyList<PvfToken> readOnlyList2 = read(Floor2DungeonPath);
		MinimumLevel = PvfApostateCastleCatalog.PositiveToken(readOnlyList2, "minimum required level");
		BasisLevel = PvfApostateCastleCatalog.PositiveToken(readOnlyList2, "basis level");
		IReadOnlyList<PvfToken> readOnlyList3 = read("etc/dungeonetc/antievilinfo.etc");
		int num = PvfApostateCastleCatalog.ReadRequiredFame(readOnlyList3, Floor1Dungeon);
		if (num <= 0)
		{
			num = ReadChannelMinFame(readOnlyList3, 101);
		}
		RequiredFame = ((num > 0) ? num : 34749);
		Capacity = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "member limit for client");
		Fatigue = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "need fatigue");
		TimeLimitSeconds = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "dungeon clear limit time");
		StartSeconds = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "start time");
		RewardSeconds = PvfSpecialFields.OptionalInteger(readOnlyList, "reward time") ?? 2;
		DisconnectSeconds = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "disconnect wait time");
		WeeklyEntries = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "weekly max dungeon incount");
		WeeklyRewards = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "weekly max reward count");
		NeedQuestPartyJoin = PvfSpecialFields.OptionalInteger(readOnlyList, "need quest party join").GetValueOrDefault();
		int[] array = PvfSpecialFields.Integers(readOnlyList, "start coin");
		SoloStartCoins = ((array.Length >= 1 && array[0] > 0) ? array[0] : 8);
		PartyStartCoins = ((array.Length >= 2 && array[1] > 0) ? array[1] : 16);
		SingleCoinLimit = PvfSpecialFields.OptionalInteger(readOnlyList, "single coin limit") ?? 12;
		PartyCoinLimit = PvfSpecialFields.OptionalInteger(readOnlyList, "coin limit") ?? 20;
		CoinCorrectionCount = PvfSpecialFields.OptionalInteger(readOnlyList, "coin correction count") ?? 2;
		GatekeeperBonusCoins = 4;
		Recruiting = ReadArea(readOnlyList, "recruiting area");
		Waiting = ReadArea(readOnlyList, "party waiting area");
		IReadOnlyList<PvfToken> tokens = PvfSpecialFields.Blocks(readOnlyList, "floor 1 named").Single();
		ForestNamed = FirstPositiveUint(tokens, "forest");
		LakeNamed = FirstPositiveUint(tokens, "lake");
		CampNamed = FirstPositiveUint(tokens, "camp");
		DoorKeeperNamed = FirstPositiveUint(tokens, "door keeper");
		IReadOnlyList<PvfToken> tokens2 = PvfSpecialFields.Blocks(readOnlyList, "floor 2 named").Single();
		ZermioNamed = FirstPositiveUint(tokens2, "zermio");
		int[] source2 = PvfSpecialFields.Integers(tokens2, "next at");
		ZermioStops = (from c in source2.Chunk(2)
			where c.Length == 2
			select new Position(c[0], c[1])).ToArray();
		if (ZermioStops.Length == 0)
		{
			ZermioStops = new Position[3]
			{
				new Position(3, 0),
				new Position(1, 0),
				new Position(2, 1)
			};
		}
		ZermioKillTroopScore = PvfSpecialFields.OptionalInteger(tokens2, "kill troop score") ?? 500;
		Floor2Boss = checked((uint)PvfApostateCastleCatalog.PositiveToken(readOnlyList, "floor 2 boss index"));
		IReadOnlyList<PvfToken> tokens3 = PvfSpecialFields.Blocks(readOnlyList, "troop gauge").Single();
		TroopMaxScore = PvfSpecialFields.OptionalInteger(tokens3, "max score") ?? 1000;
		TroopKillScore = PvfSpecialFields.OptionalInteger(tokens3, "score per kill") ?? 65;
		IReadOnlyList<PvfToken> tokens4 = PvfSpecialFields.Blocks(readOnlyList, "fever gauge").Single();
		FeverMaxScore = PvfSpecialFields.OptionalInteger(tokens4, "max score") ?? 1000;
		FeverKillScore = PvfSpecialFields.OptionalInteger(tokens4, "score per kill") ?? 125;
		Floor1MazeCount = Math.Max(1, Enumerable.Count(source, (PvfToken t) => t.Kind == 3 && t.Label == "maze info"));
		Drops = new PvfConquest115DropPool(readOnlyList2, readOnlyList, read("etc/dungeondroptablebygroup.etc"), findEquipment, findStackable, requireHighestEquipmentLevel: true);
		RulesHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			Cos = readOnlyList.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text }).ToArray(),
			Dgn1f = source.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text }).ToArray(),
			Dgn2f = readOnlyList2.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text }).ToArray()
		})));
	}

	public int SelectMaze(Random random)
	{
		return random.Next(Floor1MazeCount);
	}

	private static int ReadChannelMinFame(IReadOnlyList<PvfToken> antiEvil, int channelKind)
	{
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Blocks(antiEvil, "specific info").FirstOrDefault((IReadOnlyList<PvfToken> r) => PvfSpecialFields.OptionalInteger(r, "channel kind") == channelKind);
		if (readOnlyList != null)
		{
			return PvfSpecialFields.OptionalInteger(readOnlyList, "channel enter min fame").GetValueOrDefault();
		}
		return 0;
	}

	private static uint FirstPositiveUint(IReadOnlyList<PvfToken> tokens, string label)
	{
		int[] array = PvfSpecialFields.Integers(tokens, label);
		if (array.Length == 0 || array[0] <= 0)
		{
			throw Bad("missing positive monster id for " + label);
		}
		return checked((uint)array[0]);
	}

	private static PvfLegionCatalog.Area ReadArea(IReadOnlyList<PvfToken> tokens, string label)
	{
		int[] array = PvfSpecialFields.Integers(tokens, label);
		if (array.Length != 4 || array[0] <= 0 || array[1] < 0 || array[2] < 0 || array[3] < 0)
		{
			throw Bad("invalid area " + label);
		}
		return new PvfLegionCatalog.Area(array[0], array[1], array[2], array[3]);
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Moon Lake catalog: " + detail);
	}
}

public sealed class PvfNightmareCatalog
{
	public sealed record DungeonSlot(int Index, int DungeonId, string DungeonPath, uint BossMonsterId);

	public sealed record FixedReward(uint Item, uint Count);

	public const string NormalPath = "contents/2025/unshacklednightmare/etc/normal.ctp";

	public const string ChallengePath = "contents/2025/unshacklednightmare/etc/challenge.ctp";

	public const int WeeklyChannelType = 108;

	public const int ChallengeChannelType = 109;

	public int MinimumLevel { get; }

	public int BasisLevel { get; }

	public int RequiredFame { get; }

	public int WeeklyCapacity { get; }

	public int WeeklyFatigue { get; }

	public int WeeklyTimeLimitSeconds { get; }

	public int WeeklyStartSeconds { get; }

	public int WeeklyRewardSeconds { get; }

	public int WeeklyDisconnectSeconds { get; }

	public int WeeklyEntries { get; }

	public int WeeklyRewards { get; }

	public int WeeklyCoinLimit { get; }

	public int WeeklyCounterDungeon { get; }

	public PvfLegionCatalog.Area WeeklyRecruiting { get; }

	public PvfLegionCatalog.Area WeeklyWaiting { get; }

	public DungeonSlot[] WeeklySlots { get; }

	public PvfConquest115DropPool WeeklyDrops { get; }

	public int ChallengeCapacity { get; }

	public int ChallengeFatigue { get; }

	public int ChallengeTimeLimitSeconds { get; }

	public int ChallengeStartSeconds { get; }

	public int ChallengeRewardSeconds { get; }

	public int ChallengeDisconnectSeconds { get; }

	public int ChallengeCounterDungeon { get; }

	public PvfLegionCatalog.Area ChallengeRecruiting { get; }

	public PvfLegionCatalog.Area ChallengeWaiting { get; }

	public DungeonSlot[] ChallengeSlots { get; }

	public int ActionPointKillMonster { get; }

	public int ActionPointTimePenalty { get; }

	public int ActionPointHitPenalty { get; }

	public int ActionPointPotionPenalty { get; }

	public int ActionPointDiePenalty { get; }

	public FixedReward[] ChallengeMonthlyRateRewards { get; }

	public IReadOnlyDictionary<int, FixedReward[]> ChallengeMonthlyBestRewards { get; }

	public DateTimeOffset RotationStart { get; }

	public string WeeklyRulesHash { get; }

	public string ChallengeRulesHash { get; }

	public PvfNightmareCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, PvfCompiledTable> readTable, IReadOnlyDictionary<int, string> dungeons, Func<uint, PvfContentRecord?> findEquipment, Func<uint, PvfContentRecord?> findStackable)
	{
		PvfCompiledTable pvfCompiledTable = readTable("contents/2025/unshacklednightmare/etc/normal.ctp");
		PvfCompiledTable pvfCompiledTable2 = readTable("contents/2025/unshacklednightmare/etc/challenge.ctp");
		WeeklySlots = ParseSlots(pvfCompiledTable, dungeons);
		ChallengeSlots = ParseSlots(pvfCompiledTable2, dungeons);
		if (WeeklySlots.Length == 0 || ChallengeSlots.Length == 0)
		{
			throw Bad("missing weekly or challenge dungeon slots");
		}
		WeeklyCounterDungeon = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[incount dungeon index]");
		ChallengeCounterDungeon = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable2, -1L, "[incount dungeon index]");
		IReadOnlyList<PvfToken> readOnlyList = read(WeeklySlots[0].DungeonPath);
		MinimumLevel = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "minimum required level");
		BasisLevel = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "basis level");
		IReadOnlyList<PvfToken> readOnlyList2 = read("etc/dungeonetc/antievilinfo.etc");
		int num = PvfApostateCastleCatalog.ReadRequiredFame(readOnlyList2, WeeklyCounterDungeon);
		if (num <= 0)
		{
			IReadOnlyList<PvfToken> readOnlyList3 = PvfSpecialFields.Blocks(readOnlyList2, "specific info").FirstOrDefault((IReadOnlyList<PvfToken> r) => PvfSpecialFields.OptionalInteger(r, "channel kind") == 108);
			num = ((readOnlyList3 != null) ? PvfSpecialFields.OptionalInteger(readOnlyList3, "channel enter min fame").GetValueOrDefault() : 0);
		}
		RequiredFame = ((num > 0) ? num : 71179);
		WeeklyCapacity = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[member limit for client]");
		WeeklyFatigue = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[need fatigue]");
		WeeklyTimeLimitSeconds = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[dungeon clear limit time]");
		WeeklyStartSeconds = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[start time]");
		WeeklyRewardSeconds = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable, -1L, "[reward time]") ?? 3;
		WeeklyDisconnectSeconds = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[disconnect wait time]");
		WeeklyEntries = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[weekly max dungeon incount]");
		WeeklyRewards = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[weekly max reward count]");
		WeeklyCoinLimit = 4;
		WeeklyRecruiting = PvfCompiledTableHelpers.ReadArea(pvfCompiledTable, -1L, "[recruiting area]");
		WeeklyWaiting = PvfCompiledTableHelpers.ReadArea(pvfCompiledTable, -1L, "[party waiting area]");
		WeeklyDrops = new PvfConquest115DropPool(readOnlyList, pvfCompiledTable, read("etc/dungeondroptablebygroup.etc"), findEquipment, findStackable, requireHighestEquipmentLevel: true);
		ChallengeCapacity = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable2, -1L, "[member limit for client]");
		ChallengeFatigue = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable2, -1L, "[need fatigue]").GetValueOrDefault();
		ChallengeTimeLimitSeconds = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable2, -1L, "[dungeon clear limit time]");
		ChallengeStartSeconds = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable2, -1L, "[start time]");
		ChallengeRewardSeconds = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable2, -1L, "[reward time]") ?? 3;
		ChallengeDisconnectSeconds = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable2, -1L, "[disconnect wait time]");
		ChallengeRecruiting = PvfCompiledTableHelpers.ReadArea(pvfCompiledTable2, -1L, "[recruiting area]");
		ChallengeWaiting = PvfCompiledTableHelpers.ReadArea(pvfCompiledTable2, -1L, "[party waiting area]");
		PvfCompiledRecord pvfCompiledRecord = PvfCompiledTableHelpers.TryField(pvfCompiledTable2, -1L, "[action point value]");
		long parent = pvfCompiledRecord?.Index ?? (-1);
		ActionPointKillMonster = ((pvfCompiledRecord != null) ? (PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable2, parent, "[kill monster]") ?? 1000000) : 1000000);
		ActionPointTimePenalty = ((pvfCompiledRecord != null) ? (PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable2, parent, "[time penalty]") ?? (-1)) : (-1));
		ActionPointHitPenalty = ((pvfCompiledRecord != null) ? (PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable2, parent, "[hit penalty]") ?? (-40)) : (-40));
		ActionPointPotionPenalty = ((pvfCompiledRecord != null) ? (PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable2, parent, "[use potion penalty]") ?? (-15000)) : (-15000));
		ActionPointDiePenalty = ((pvfCompiledRecord != null) ? (PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable2, parent, "[die penalty]") ?? (-50000)) : (-50000));
		List<FixedReward> list = new List<FixedReward>();
		PvfCompiledRecord pvfCompiledRecord2 = PvfCompiledTableHelpers.TryField(pvfCompiledTable2, -1L, "[rate ranking reward]");
		if ((object)pvfCompiledRecord2 != null && pvfCompiledRecord2.Cells.Length >= 3)
		{
			int num2 = PvfCompiledTableHelpers.Number(pvfCompiledRecord2.Cells[1]);
			int num3 = PvfCompiledTableHelpers.Number(pvfCompiledRecord2.Cells[2]);
			if (num2 > 0 && num3 > 0 && findStackable((uint)num2) != null)
			{
				list.Add(new FixedReward((uint)num2, (uint)num3));
			}
		}
		ChallengeMonthlyRateRewards = list.ToArray();
		Dictionary<int, FixedReward[]> dictionary = new Dictionary<int, FixedReward[]>();
		PvfCompiledRecord pvfCompiledRecord3 = PvfCompiledTableHelpers.TryField(pvfCompiledTable2, -1L, "[best ranking reward]");
		if ((object)pvfCompiledRecord3 != null)
		{
			foreach (PvfCompiledRecord item in PvfCompiledTableHelpers.Children(pvfCompiledTable2, pvfCompiledRecord3.Index, "[info]"))
			{
				int key = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable2, item.Index, "[dungeon index]");
				PvfCompiledRecord pvfCompiledRecord4 = PvfCompiledTableHelpers.TryField(pvfCompiledTable2, item.Index, "[reward]");
				if ((object)pvfCompiledRecord4 == null)
				{
					continue;
				}
				int[] array = pvfCompiledRecord4.Cells.Select(PvfCompiledTableHelpers.Number).ToArray();
				List<FixedReward> list2 = new List<FixedReward>();
				for (int num4 = 0; num4 + 1 < array.Length; num4 += 2)
				{
					if (array[num4] > 0 && array[num4 + 1] > 0 && findStackable((uint)array[num4]) != null)
					{
						list2.Add(new FixedReward((uint)array[num4], (uint)array[num4 + 1]));
					}
				}
				dictionary[key] = list2.ToArray();
			}
		}
		ChallengeMonthlyBestRewards = dictionary;
		PvfCompiledRecord pvfCompiledRecord5 = PvfCompiledTableHelpers.TryField(pvfCompiledTable, -1L, "[rotation start time]");
		string text;
		if ((object)pvfCompiledRecord5 != null)
		{
			PvfCompiledCell[] cells = pvfCompiledRecord5.Cells;
			if (cells != null && cells.Length >= 1 && pvfCompiledRecord5.Cells[0].Text != null)
			{
				text = pvfCompiledRecord5.Cells[0].Text;
				goto IL_05cf;
			}
		}
		text = "2025-05-01 06:00:00";
		goto IL_05cf;
		IL_05cf:
		string s = text;
		RotationStart = (DateTime.TryParse(s, out var result) ? new DateTimeOffset(result, TimeSpan.FromHours(8)) : new DateTimeOffset(2025, 5, 1, 6, 0, 0, TimeSpan.FromHours(8)));
		WeeklyRulesHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			Ctp = pvfCompiledTable.Sha256,
			Slots = WeeklySlots.Select((DungeonSlot dungeonSlot) => dungeonSlot.DungeonId).ToArray()
		})));
		ChallengeRulesHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			Ctp = pvfCompiledTable2.Sha256,
			Slots = ChallengeSlots.Select((DungeonSlot dungeonSlot) => dungeonSlot.DungeonId).ToArray()
		})));
	}

	public int ActiveWeeklySlotIndex(DateTimeOffset now)
	{
		long num = (long)Math.Floor((now - RotationStart).TotalDays);
		return (int)(Math.Max(0L, num / 7) % WeeklySlots.Length);
	}

	public DungeonSlot ActiveWeeklySlot(DateTimeOffset now)
	{
		return WeeklySlots[ActiveWeeklySlotIndex(now)];
	}

	public int ActiveChallengeSlotIndex(DateTimeOffset now)
	{
		DateTimeOffset dateTimeOffset = now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6.0);
		DateTimeOffset dateTimeOffset2 = RotationStart.ToOffset(TimeSpan.FromHours(8)).AddHours(-6.0);
		int num = ((dateTimeOffset.Year - dateTimeOffset2.Year) * 12 + (dateTimeOffset.Month - dateTimeOffset2.Month)) % ChallengeSlots.Length;
		if (num >= 0)
		{
			return num;
		}
		return num + ChallengeSlots.Length;
	}

	public DungeonSlot ActiveChallengeSlot(DateTimeOffset now)
	{
		return ChallengeSlots[ActiveChallengeSlotIndex(now)];
	}

	public static string MonthlyPeriod(DateTimeOffset now)
	{
		DateTimeOffset value = now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6.0);
		return $"M:{value:yyyy-MM}";
	}

	public FixedReward[] ChallengeRewardsFor(int dungeonId)
	{
		List<FixedReward> list = new List<FixedReward>(ChallengeMonthlyRateRewards);
		if (ChallengeMonthlyBestRewards.TryGetValue(dungeonId, out FixedReward[] value))
		{
			list.AddRange(value);
		}
		return list.ToArray();
	}

	private static DungeonSlot[] ParseSlots(PvfCompiledTable ctp, IReadOnlyDictionary<int, string> dungeons)
	{
		int[] array = PvfCompiledTableHelpers.Integers(ctp, -1L, "[dungeon slot info list]");
		List<DungeonSlot> list = new List<DungeonSlot>();
		for (int i = 0; i + 2 < array.Length; i += 3)
		{
			int num = array[i];
			uint bossMonsterId = checked((uint)array[i + 2]);
			if (!dungeons.TryGetValue(num, out string value))
			{
				throw Bad("missing dungeon path " + num);
			}
			string dungeonPath = value.Replace('\\', '/');
			list.Add(new DungeonSlot(list.Count, num, dungeonPath, bossMonsterId));
		}
		return list.ToArray();
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Nightmare catalog: " + detail);
	}
}

public sealed class PvfTempleOfDeathCatalog
{
	public readonly record struct Position(int X, int Y);

	public readonly record struct MoraleGain(bool IsLevel, int Value);

	public sealed record Phase0MazeCoords(Position Taigo, Position Ostry);

	public const string Path = "contents/2025/templeofdeath/etc/templeofdeath.cos";

	public const int ChannelType = 103;

	public const string ChannelToken = "[temple_of_death]";

	public const int TypeCamirak = 25;

	public const int TypeRubra = 26;

	public const int TypeTaigo = 27;

	public const int TypeOstry = 28;

	public const int TypeVeroro = 29;

	public const int TypeCenir = 30;

	public const int TypeMoveDungeon = 31;

	public int[] PhaseDungeons { get; }

	public string[] PhaseDungeonPaths { get; }

	public int CounterDungeon { get; }

	public int MinimumLevel { get; }

	public int BasisLevel { get; }

	public int RequiredFame { get; }

	public int Capacity { get; }

	public int Fatigue { get; }

	public int TimeLimitSeconds { get; }

	public int StartSeconds { get; }

	public int RewardSeconds { get; }

	public int DisconnectSeconds { get; }

	public int WeeklyEntries { get; }

	public int WeeklyRewards { get; }

	public int SoloStartCoins { get; }

	public int PartyStartCoins { get; }

	public int CoinCorrectionCount { get; }

	public int NeedQuestPartyJoin { get; }

	public uint CamirakMonster { get; }

	public uint RubraMonster { get; }

	public uint TaigoMonster { get; }

	public uint OstryMonster { get; }

	public uint VeroroMonster { get; }

	public uint CenirMonster { get; }

	public uint VissimaBoss { get; }

	public int SummonMonsterLevel { get; }

	public int Phase1LimitSeconds { get; }

	public int MoraleBeginLevel { get; }

	public int MoraleBeginExp { get; }

	public int MoraleLevelMax { get; }

	public int MoraleLevelUpExp { get; }

	public IReadOnlyDictionary<uint, MoraleGain> MoraleAddValues { get; }

	public IReadOnlyDictionary<uint, uint> RealMonsterAliases { get; }

	public Position[] VeroroGrid { get; }

	public Position[] CenirGrid { get; }

	public Position[] VissimaGrid { get; }

	public Position[] CannotMoveGrid { get; }

	public int[][] CardEffectPools { get; }

	public int[] VissimaSubEffectPool { get; }

	public IReadOnlyDictionary<uint, int> InteractiveTypeByPassiveObject { get; }

	public IReadOnlyDictionary<int, uint> PassiveObjectByInteractiveType { get; }

	public IReadOnlyDictionary<int, string> InteractiveNameByType { get; }

	public Phase0MazeCoords[] Phase1Mazes { get; }

	public int Phase1MazeCount { get; }

	public int Phase2MazeCount { get; }

	public PvfLegionCatalog.Area Recruiting { get; }

	public PvfLegionCatalog.Area Waiting { get; }

	public PvfConquest115DropPool Drops { get; }

	public string RulesHash { get; }

	public PvfTempleOfDeathCatalog(Func<string, IReadOnlyList<PvfToken>> read, IReadOnlyDictionary<int, string> dungeons, Func<uint, PvfContentRecord?> findEquipment, Func<uint, PvfContentRecord?> findStackable)
	{
		IReadOnlyList<PvfToken> readOnlyList = read("contents/2025/templeofdeath/etc/templeofdeath.cos");
		int[] array = PvfSpecialFields.Integers(readOnlyList, "dungeon phase");
		List<(int, int)> list = new List<(int, int)>();
		for (int i = 0; i + 1 < array.Length; i += 2)
		{
			list.Add((array[i], array[i + 1]));
		}
		PhaseDungeons = list.OrderBy(((int Order, int Dungeon) p) => p.Order).Select(((int Order, int Dungeon) p) => p.Dungeon).ToArray();
		if (PhaseDungeons.Length != 3)
		{
			throw Bad("expected 3 dungeon phases");
		}
		PhaseDungeonPaths = PhaseDungeons.Select((int d) =>
		{
			if (!dungeons.TryGetValue(d, out string value5))
			{
				throw Bad("missing dgn path " + d);
			}
			return value5.Replace('\\', '/');
		}).ToArray();
		CounterDungeon = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "incount dungeon index");
		if (CounterDungeon != PhaseDungeons[2])
		{
			throw Bad("incount dungeon mismatch");
		}
		IReadOnlyList<PvfToken> readOnlyList2 = read(PhaseDungeonPaths[0]);
		IReadOnlyList<PvfToken> source = read(PhaseDungeonPaths[1]);
		IReadOnlyList<PvfToken> readOnlyList3 = read(PhaseDungeonPaths[2]);
		MinimumLevel = PvfApostateCastleCatalog.PositiveToken(readOnlyList3, "minimum required level");
		BasisLevel = PvfApostateCastleCatalog.PositiveToken(readOnlyList3, "basis level");
		IReadOnlyList<PvfToken> readOnlyList4 = read("etc/dungeonetc/antievilinfo.etc");
		int num = PvfApostateCastleCatalog.ReadRequiredFame(readOnlyList4, CounterDungeon);
		if (num <= 0)
		{
			IReadOnlyList<PvfToken> readOnlyList5 = PvfSpecialFields.Blocks(readOnlyList4, "specific info").FirstOrDefault((IReadOnlyList<PvfToken> r) => PvfSpecialFields.OptionalInteger(r, "channel kind") == 103);
			num = ((readOnlyList5 != null) ? PvfSpecialFields.OptionalInteger(readOnlyList5, "channel enter min fame").GetValueOrDefault() : 0);
		}
		RequiredFame = ((num > 0) ? num : 55950);
		Capacity = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "member limit for client");
		Fatigue = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "need fatigue");
		TimeLimitSeconds = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "dungeon clear limit time");
		StartSeconds = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "start time");
		RewardSeconds = PvfSpecialFields.OptionalInteger(readOnlyList, "reward time") ?? 2;
		DisconnectSeconds = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "disconnect wait time");
		WeeklyEntries = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "weekly max dungeon incount");
		WeeklyRewards = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "weekly max reward count");
		NeedQuestPartyJoin = PvfSpecialFields.OptionalInteger(readOnlyList, "need quest party join").GetValueOrDefault();
		int[] array2 = PvfSpecialFields.Integers(readOnlyList, "start coin");
		SoloStartCoins = ((array2.Length >= 1 && array2[0] > 0) ? array2[0] : 8);
		PartyStartCoins = ((array2.Length >= 2 && array2[1] > 0) ? array2[1] : 16);
		CoinCorrectionCount = PvfSpecialFields.OptionalInteger(readOnlyList, "coin correction count") ?? 2;
		Recruiting = ReadArea(readOnlyList, "recruiting area");
		Waiting = ReadArea(readOnlyList, "party waiting area");
		IReadOnlyList<PvfToken> readOnlyList6 = PvfSpecialFields.Blocks(readOnlyList, "major monster type").Single();
		Dictionary<string, uint> dictionary = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
		for (int num2 = 0; num2 + 1 < readOnlyList6.Count; num2 += 2)
		{
			if (readOnlyList6[num2].IsInteger && readOnlyList6[num2 + 1].Text != null)
			{
				dictionary[readOnlyList6[num2 + 1].Text] = checked((uint)readOnlyList6[num2].Bits);
			}
		}
		CamirakMonster = dictionary.GetValueOrDefault("Camirak", 109017602u);
		RubraMonster = dictionary.GetValueOrDefault("Rubra", 109017603u);
		TaigoMonster = dictionary.GetValueOrDefault("Taigo", 109017604u);
		OstryMonster = dictionary.GetValueOrDefault("Ostry", 109017605u);
		VeroroMonster = dictionary.GetValueOrDefault("Veroro", 109017606u);
		CenirMonster = dictionary.GetValueOrDefault("Cenir", 109017607u);
		VissimaBoss = checked((uint)PvfApostateCastleCatalog.PositiveToken(readOnlyList, "last monster index"));
		SummonMonsterLevel = PvfSpecialFields.OptionalInteger(readOnlyList, "summon monster level") ?? 120;
		Phase1LimitSeconds = PvfSpecialFields.OptionalInteger(readOnlyList, "phase 1 limit sec") ?? 100;
		MoraleBeginLevel = PvfSpecialFields.OptionalInteger(readOnlyList, "morale begin level") ?? 4;
		MoraleBeginExp = PvfSpecialFields.OptionalInteger(readOnlyList, "morale begin exp").GetValueOrDefault();
		MoraleLevelMax = PvfSpecialFields.OptionalInteger(readOnlyList, "morale level max") ?? 100;
		MoraleLevelUpExp = Math.Max(1, PvfSpecialFields.OptionalInteger(readOnlyList, "morale level up exp") ?? 100);
		Dictionary<uint, MoraleGain> dictionary2 = new Dictionary<uint, MoraleGain>();
		foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(readOnlyList, "morale add value"))
		{
			for (int num3 = 0; num3 + 2 < item.Count; num3 += 3)
			{
				if (item[num3].IsInteger && item[num3 + 1].Text != null && item[num3 + 2].IsInteger)
				{
					bool isLevel = item[num3 + 1].Text.Equals("lv", StringComparison.OrdinalIgnoreCase);
					dictionary2[checked((uint)item[num3].Bits)] = new MoraleGain(isLevel, item[num3 + 2].Bits);
				}
			}
		}
		MoraleAddValues = dictionary2;
		Dictionary<uint, uint> dictionary3 = new Dictionary<uint, uint>();
		int[] array3 = PvfSpecialFields.Integers(readOnlyList, "real monster index");
		for (int num4 = 0; num4 + 1 < array3.Length; num4 += 2)
		{
			if (array3[num4] > 0 && array3[num4 + 1] > 0)
			{
				checked
				{
					dictionary3[(uint)array3[num4 + 1]] = (uint)array3[num4];
				}
			}
		}
		RealMonsterAliases = dictionary3;
		Dictionary<string, Position[]> dictionary4 = new Dictionary<string, Position[]>(StringComparer.OrdinalIgnoreCase);
		foreach (IReadOnlyList<PvfToken> item2 in PvfSpecialFields.Blocks(readOnlyList, "candidate grid"))
		{
			foreach (IReadOnlyList<PvfToken> item3 in PvfSpecialFields.Blocks(item2, "target"))
			{
				string text = null;
				for (int num5 = 0; num5 + 1 < item3.Count; num5++)
				{
					if (item3[num5].Kind == 3 && item3[num5].Label == "type" && item3[num5 + 1].Text != null)
					{
						text = item3[num5 + 1].Text;
						break;
					}
				}
				if (text != null)
				{
					int[] array4 = PvfSpecialFields.Integers(item3, "grid");
					List<Position> list2 = new List<Position>();
					for (int num6 = 0; num6 + 1 < array4.Length; num6 += 2)
					{
						list2.Add(new Position(array4[num6], array4[num6 + 1]));
					}
					dictionary4[text] = list2.ToArray();
				}
			}
		}
		VeroroGrid = ((dictionary4.TryGetValue("veroro", out var value) && value.Length != 0) ? value : new Position[6]
		{
			new Position(2, 0),
			new Position(4, 0),
			new Position(1, 1),
			new Position(5, 1),
			new Position(2, 2),
			new Position(4, 2)
		});
		CenirGrid = ((dictionary4.TryGetValue("cenir", out var value2) && value2.Length != 0) ? value2 : new Position[4]
		{
			new Position(3, 0),
			new Position(3, 2),
			new Position(2, 1),
			new Position(4, 1)
		});
		VissimaGrid = ((dictionary4.TryGetValue("vissima", out var value3) && value3.Length != 0) ? value3 : new Position[5]
		{
			new Position(2, 1),
			new Position(3, 0),
			new Position(3, 1),
			new Position(3, 2),
			new Position(4, 1)
		});
		CannotMoveGrid = ((dictionary4.TryGetValue("cannot move", out var value4) && value4.Length != 0) ? value4 : new Position[3]
		{
			new Position(0, 0),
			new Position(0, 1),
			new Position(0, 2)
		});
		List<int[]> list3 = new List<int[]>();
		int[] array5 = new int[3] { 13, 14, 15 };
		foreach (IReadOnlyList<PvfToken> item4 in PvfSpecialFields.Blocks(readOnlyList, "card list"))
		{
			foreach (IReadOnlyList<PvfToken> item5 in PvfSpecialFields.Blocks(item4, "card"))
			{
				int[] array6 = PvfSpecialFields.Integers(item5, "effect id list");
				if (array6.Length != 0)
				{
					list3.Add(array6);
				}
				int[] array7 = PvfSpecialFields.Integers(item5, "sub effect id list");
				if (array7.Length != 0)
				{
					array5 = array7;
				}
			}
		}
		CardEffectPools = ((list3.Count == 4) ? list3.ToArray() : new int[4][]
		{
			new int[3] { 0, 1, 2 },
			new int[3] { 3, 4, 5 },
			new int[3] { 6, 7, 8 },
			new int[4] { 9, 10, 11, 12 }
		});
		VissimaSubEffectPool = array5;
		Dictionary<uint, int> dictionary5 = new Dictionary<uint, int>();
		Dictionary<int, uint> dictionary6 = new Dictionary<int, uint>();
		Dictionary<int, string> dictionary7 = new Dictionary<int, string>();
		foreach (IReadOnlyList<PvfToken> item6 in PvfSpecialFields.Blocks(readOnlyList, "interactive object type"))
		{
			int num7 = 1;
			for (int num8 = 0; num8 + 2 < item6.Count; num8 += 3)
			{
				if (item6[num8].Text != null && item6[num8 + 1].IsInteger)
				{
					uint num9 = checked((uint)item6[num8 + 1].Bits);
					dictionary5[num9] = num7;
					dictionary6[num7] = num9;
					dictionary7[num7] = item6[num8].Text;
					num7++;
				}
			}
		}
		InteractiveTypeByPassiveObject = dictionary5;
		PassiveObjectByInteractiveType = dictionary6;
		InteractiveNameByType = dictionary7;
		List<Phase0MazeCoords> list4 = new List<Phase0MazeCoords>();
		int[] array8 = (from p in readOnlyList2.Select((PvfToken t, int idx) => (t: t, idx: idx))
			where p.t.Kind == 3 && p.t.Label == "maze info"
			select p.idx).ToArray();
		for (int num10 = 0; num10 < array8.Length; num10++)
		{
			int num11 = array8[num10];
			int num12 = ((num10 + 1 < array8.Length) ? array8[num10 + 1] : readOnlyList2.Count);
			PvfToken[] tokens = readOnlyList2.Skip(num11).Take(num12 - num11).ToArray();
			int[] array9 = PvfSpecialFields.Integers(tokens, "taigo map");
			int[] array10 = PvfSpecialFields.Integers(tokens, "ostry map");
			Position taigo = ((array9.Length == 2) ? new Position(array9[0], array9[1]) : new Position(1, 2));
			Position ostry = ((array10.Length == 2) ? new Position(array10[0], array10[1]) : new Position(3, 0));
			list4.Add(new Phase0MazeCoords(taigo, ostry));
		}
		Phase1Mazes = ((list4.Count > 0) ? list4.ToArray() : new Phase0MazeCoords[1]
		{
			new Phase0MazeCoords(new Position(1, 2), new Position(3, 0))
		});
		Phase1MazeCount = Math.Max(1, array8.Length);
		Phase2MazeCount = Math.Max(1, Enumerable.Count(source, (PvfToken t) => t.Kind == 3 && t.Label == "maze info"));
		Drops = new PvfConquest115DropPool(readOnlyList3, readOnlyList, read("etc/dungeondroptablebygroup.etc"), findEquipment, findStackable, requireHighestEquipmentLevel: true);
		RulesHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			Cos = readOnlyList.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text }).ToArray(),
			Dgn1 = readOnlyList2.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text }).ToArray(),
			Dgn2 = source.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text }).ToArray(),
			Dgn3 = readOnlyList3.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text }).ToArray()
		})));
	}

	public int SelectMaze(Random random)
	{
		return random.Next(Phase1MazeCount);
	}

	public int SelectPhase2Maze(Random random)
	{
		return random.Next(Phase2MazeCount);
	}

	public uint CanonicalMonster(uint monsterId)
	{
		if (!RealMonsterAliases.TryGetValue(monsterId, out var value))
		{
			return monsterId;
		}
		return value;
	}

	public Phase0MazeCoords Phase1CoordsFor(int mazeIndex)
	{
		return Phase1Mazes[Math.Clamp(mazeIndex, 0, Phase1Mazes.Length - 1)];
	}

	public byte MonsterRankFor(uint monsterId)
	{
		uint num = CanonicalMonster(monsterId);
		if (num == CamirakMonster || num == CenirMonster || num == VissimaBoss)
		{
			return 3;
		}
		if (num == RubraMonster || num == TaigoMonster || num == OstryMonster || num == VeroroMonster)
		{
			return 2;
		}
		return 0;
	}

	private static PvfLegionCatalog.Area ReadArea(IReadOnlyList<PvfToken> tokens, string label)
	{
		int[] array = PvfSpecialFields.Integers(tokens, label);
		if (array.Length != 4 || array[0] <= 0 || array[1] < 0 || array[2] < 0 || array[3] < 0)
		{
			throw Bad("invalid area " + label);
		}
		return new PvfLegionCatalog.Area(array[0], array[1], array[2], array[3]);
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Temple of Death catalog: " + detail);
	}
}

public sealed class PvfWorldBossCatalog
{
	public sealed record BossRotation(int RotationNo, uint BossMonsterId, int NormalDungeonId, int ChallengeDungeonId, int ExerciseNormalDungeonId, int ExerciseChallengeDungeonId);

	public sealed record FixedReward(uint Item, uint Count);

	public const string MainPath = "contents/2025/worldbosscontagion/etc/main.ctp";

	public const int ChannelType = 113;

	public const string ChannelToken = "[world_boss]";

	public int CounterDungeon { get; }

	public int MinimumLevel { get; }

	public int BasisLevel { get; }

	public int RequiredFame { get; }

	public int Capacity { get; }

	public int Fatigue { get; }

	public int TimeLimitSeconds { get; }

	public int CoinPenaltySeconds { get; }

	public int StartSeconds { get; }

	public int RewardSeconds { get; }

	public int DisconnectSeconds { get; }

	public long BossHp { get; }

	public PvfLegionCatalog.Area Recruiting { get; }

	public PvfLegionCatalog.Area Waiting { get; }

	public BossRotation[] Rotations { get; }

	public IReadOnlyDictionary<int, string> DungeonPaths { get; }

	public FixedReward[] ContributeRewards { get; }

	public FixedReward KillReward { get; }

	public string RulesHash { get; }

	public PvfWorldBossCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, PvfCompiledTable> readTable, IReadOnlyDictionary<int, string> dungeons)
	{
		PvfCompiledTable pvfCompiledTable = readTable("contents/2025/worldbosscontagion/etc/main.ctp");
		CounterDungeon = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[incount dungeon index]");
		MinimumLevel = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable, -1L, "[recommand level for client]") ?? 115;
		Fatigue = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable, -1L, "[need fatigue]").GetValueOrDefault();
		Capacity = 4;
		TimeLimitSeconds = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[dungeon clear limit time]");
		StartSeconds = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[start time]");
		RewardSeconds = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable, -1L, "[reward time]") ?? 1;
		DisconnectSeconds = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[disconnect wait time]");
		Recruiting = PvfCompiledTableHelpers.ReadArea(pvfCompiledTable, -1L, "[recruiting area]");
		Waiting = PvfCompiledTableHelpers.ReadArea(pvfCompiledTable, -1L, "[party waiting area]");
		PvfCompiledRecord pvfCompiledRecord = PvfCompiledTableHelpers.TryField(pvfCompiledTable, -1L, "[contents info]");
		long parent = pvfCompiledRecord?.Index ?? (-1);
		double num;
		if (pvfCompiledRecord != null)
		{
			PvfCompiledRecord pvfCompiledRecord2 = PvfCompiledTableHelpers.TryField(pvfCompiledTable, parent, "[boss hp]");
			if ((object)pvfCompiledRecord2 != null)
			{
				PvfCompiledCell[] cells = pvfCompiledRecord2.Cells;
				if (cells != null && cells.Length >= 1)
				{
					double? number = pvfCompiledRecord2.Cells[0].Number;
					if (number.HasValue)
					{
						double valueOrDefault = number.GetValueOrDefault();
						num = valueOrDefault;
						goto IL_015e;
					}
				}
			}
		}
		num = 100000000000.0;
		goto IL_015e;
		IL_015e:
		double a = num;
		BossHp = Math.Max(1000000L, (long)Math.Round(a));
		CoinPenaltySeconds = ((pvfCompiledRecord != null) ? (PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable, parent, "[coin penalty time]") ?? 20) : 20);
		PvfCompiledRecord pvfCompiledRecord3 = PvfCompiledTableHelpers.Field(pvfCompiledTable, -1L, "[dungeon info]");
		List<BossRotation> list = new List<BossRotation>();
		Dictionary<int, string> dictionary = new Dictionary<int, string>();
		foreach (PvfCompiledRecord item in PvfCompiledTableHelpers.Children(pvfCompiledTable, pvfCompiledRecord3.Index, "[info]"))
		{
			int rotationNo = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, item.Index, "[rotation no]");
			uint bossMonsterId = checked((uint)PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, item.Index, "[boss monster Index]"));
			int num2 = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, item.Index, "[normal dungeon Index]");
			int num3 = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, item.Index, "[challenge dungeon Index]");
			int num4 = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, item.Index, "[exercise normal dungeon Index]");
			int num5 = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, item.Index, "[exercise challenge dungeon Index]");
			int[] array = new int[4] { num2, num3, num4, num5 };
			for (int i = 0; i < array.Length; i++)
			{
				int num6 = array[i];
				if (!dictionary.ContainsKey(num6))
				{
					int key = num6;
					if (!dungeons.TryGetValue(num6, out string value))
					{
						throw Bad("missing dungeon path " + num6);
					}
					dictionary[key] = value.Replace('\\', '/');
				}
			}
			list.Add(new BossRotation(rotationNo, bossMonsterId, num2, num3, num4, num5));
		}
		if (list.Count == 0)
		{
			throw Bad("empty world boss rotations");
		}
		Rotations = list.OrderBy((BossRotation r) => r.RotationNo).ToArray();
		DungeonPaths = dictionary;
		IReadOnlyList<PvfToken> tokens = read(dictionary[Rotations[0].NormalDungeonId]);
		BasisLevel = PvfApostateCastleCatalog.PositiveToken(tokens, "basis level");
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Blocks(read("etc/dungeonetc/antievilinfo.etc"), "specific info").FirstOrDefault((IReadOnlyList<PvfToken> r) => PvfSpecialFields.OptionalInteger(r, "channel kind") == 113);
		int num7 = ((readOnlyList != null) ? PvfSpecialFields.OptionalInteger(readOnlyList, "channel enter min fame").GetValueOrDefault() : 0);
		RequiredFame = ((num7 > 0) ? num7 : 44929);
		List<FixedReward> list2 = new List<FixedReward>();
		PvfCompiledRecord pvfCompiledRecord4 = PvfCompiledTableHelpers.TryField(pvfCompiledTable, -1L, "[contribute info]");
		if ((object)pvfCompiledRecord4 != null)
		{
			foreach (PvfCompiledRecord item2 in PvfCompiledTableHelpers.Children(pvfCompiledTable, pvfCompiledRecord4.Index, "[info]"))
			{
				PvfCompiledRecord pvfCompiledRecord5 = PvfCompiledTableHelpers.TryField(pvfCompiledTable, item2.Index, "[reward]");
				if ((object)pvfCompiledRecord5 == null)
				{
					continue;
				}
				int[] array2 = pvfCompiledRecord5.Cells.Select(PvfCompiledTableHelpers.Number).ToArray();
				for (int num8 = 0; num8 + 3 < array2.Length; num8 += 4)
				{
					if (array2[num8 + 2] > 0 && array2[num8 + 3] > 0)
					{
						list2.Add(new FixedReward((uint)array2[num8 + 2], (uint)array2[num8 + 3]));
					}
				}
				if (list2.Count > 0)
				{
					break;
				}
			}
		}
		ContributeRewards = ((list2.Count > 0) ? list2.ToArray() : new FixedReward[1]
		{
			new FixedReward(10413563u, 28u)
		});
		FixedReward fixedReward = new FixedReward(10420161u, 1u);
		PvfCompiledRecord pvfCompiledRecord6 = PvfCompiledTableHelpers.TryField(pvfCompiledTable, -1L, "[kill reward]");
		if ((object)pvfCompiledRecord6 != null)
		{
			PvfCompiledCell[] cells = pvfCompiledRecord6.Cells;
			if (cells != null && cells.Length >= 2)
			{
				int num9 = PvfCompiledTableHelpers.Number(pvfCompiledRecord6.Cells[0]);
				int num10 = PvfCompiledTableHelpers.Number(pvfCompiledRecord6.Cells[1]);
				if (num9 > 0 && num10 > 0)
				{
					fixedReward = new FixedReward((uint)num9, (uint)num10);
				}
			}
		}
		KillReward = fixedReward;
		RulesHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			Main = pvfCompiledTable.Sha256,
			Rotations = Rotations.Select((BossRotation r) => r.NormalDungeonId).ToArray()
		})));
	}

	public BossRotation ActiveRotation(DateTimeOffset now)
	{
		DateOnly localDate = DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).Date);
		int selected = Cn110WorldBossDayR29.Select(localDate, Rotations.Select((BossRotation r) => r.NormalDungeonId));
		return Rotations.FirstOrDefault((BossRotation r) => r.NormalDungeonId == selected) ?? Rotations[0];
	}

	public BossRotation RotationByNo(int rotationNo)
	{
		return Rotations.FirstOrDefault((BossRotation r) => r.RotationNo == rotationNo) ?? Rotations[0];
	}

	public BossRotation RotationForDungeon(int dungeonId)
	{
		return Rotations.FirstOrDefault((BossRotation r) => r.NormalDungeonId == dungeonId || r.ChallengeDungeonId == dungeonId || r.ExerciseNormalDungeonId == dungeonId || r.ExerciseChallengeDungeonId == dungeonId) ?? Rotations[0];
	}

	public bool IsPracticeDungeon(int dungeonId)
	{
		return Rotations.Any((BossRotation r) => r.ExerciseNormalDungeonId == dungeonId || r.ExerciseChallengeDungeonId == dungeonId);
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("World Boss catalog: " + detail);
	}
}

public sealed class PvfZodiacLibraryCatalog
{
	public sealed record Position(int X, int Y);

	public sealed record SavePointEntry(byte Index, Position Position);

	public sealed record Warp(Position From, Position To);

	public const string Path = "contents/2026/grandconstellationturtlelibrary/etc/grandconstellationturtlelibrary.ctp";

	public const string DungeonPath = "contents/2026/grandconstellationturtlelibrary/dungeon/grandconstellationturtlelibrary.dgn";

	public const int ChannelType = 116;

	public const string ChannelToken = "[grand_turtle_lib]";

	public int Dungeon { get; }

	public int CounterDungeon { get; }

	public int MinimumLevel { get; }

	public int BasisLevel { get; }

	public int RequiredFame { get; }

	public int Capacity { get; }

	public int Fatigue { get; }

	public int TimeLimitSeconds { get; }

	public int StartSeconds { get; }

	public int RewardSeconds { get; }

	public int DisconnectSeconds { get; }

	public int WeeklyEntries { get; }

	public int WeeklyRewards { get; }

	public int CoinLimit { get; }

	public int CoinCorrectionCount { get; }

	public uint BossMonster { get; }

	public int BossLimitTimeSeconds { get; }

	public Position StartPos { get; }

	public Position BossPos { get; }

	public SavePointEntry[] SavePoints { get; }

	public Position[] NamedPositions { get; }

	public Position[] BuffPositions { get; }

	public Position[] BranchPositions { get; }

	public IReadOnlyDictionary<uint, uint> BookMonsterByNamed { get; }

	public uint[] ScrollMonsters { get; }

	public uint[][] NamedRotations { get; }

	public uint[] RandomBuffPassives { get; }

	public uint[] NamedKillBuffs { get; }

	public PvfLegionCatalog.Area Recruiting { get; }

	public PvfLegionCatalog.Area Waiting { get; }

	public Warp[] Warps { get; }

	public PvfConquest115DropPool Drops { get; }

	public string RulesHash { get; }

	public PvfZodiacLibraryCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, PvfCompiledTable> readTable, IReadOnlyDictionary<int, string> dungeons, Func<uint, PvfContentRecord?> findEquipment, Func<uint, PvfContentRecord?> findStackable)
	{
		PvfCompiledTable pvfCompiledTable = readTable("contents/2026/grandconstellationturtlelibrary/etc/grandconstellationturtlelibrary.ctp");
		IReadOnlyList<PvfToken> readOnlyList = read("contents/2026/grandconstellationturtlelibrary/dungeon/grandconstellationturtlelibrary.dgn");
		Dungeon = dungeons.Single((KeyValuePair<int, string> r) => r.Value.Replace('\\', '/').Equals("contents/2026/grandconstellationturtlelibrary/dungeon/grandconstellationturtlelibrary.dgn", StringComparison.OrdinalIgnoreCase)).Key;
		CounterDungeon = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[incount dungeon index]");
		if (CounterDungeon != Dungeon)
		{
			throw Bad("incount dungeon mismatch");
		}
		MinimumLevel = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "minimum required level");
		BasisLevel = PvfApostateCastleCatalog.PositiveToken(readOnlyList, "basis level");
		RequiredFame = PvfApostateCastleCatalog.ReadRequiredFame(read("etc/dungeonetc/antievilinfo.etc"), Dungeon);
		Capacity = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[member limit for client]");
		Fatigue = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[need fatigue]");
		TimeLimitSeconds = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[dungeon clear limit time]");
		StartSeconds = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[start time]");
		RewardSeconds = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable, -1L, "[reward time]") ?? 2;
		DisconnectSeconds = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[disconnect wait time]");
		WeeklyEntries = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[weekly max dungeon incount]");
		WeeklyRewards = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[weekly max reward count]");
		CoinLimit = PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[coin limit]");
		CoinCorrectionCount = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable, -1L, "[coin correction count]") ?? 2;
		checked
		{
			BossMonster = (uint)PvfCompiledTableHelpers.PositiveInt(pvfCompiledTable, -1L, "[last boss monster index]");
			BossLimitTimeSeconds = PvfCompiledTableHelpers.OptionalInt(pvfCompiledTable, -1L, "[boss limit time]") ?? 180;
			Recruiting = PvfCompiledTableHelpers.ReadArea(pvfCompiledTable, -1L, "[recruiting area]");
			Waiting = PvfCompiledTableHelpers.ReadArea(pvfCompiledTable, -1L, "[party waiting area]");
			int[] array = PvfSpecialFields.Integers(readOnlyList, "start map");
			int[] array2 = PvfSpecialFields.Integers(readOnlyList, "boss map");
			if (array.Length < 2 || array2.Length < 2)
			{
				throw Bad("start/boss map missing");
			}
			StartPos = new Position(array[0], array[1]);
			BossPos = new Position(array2[0], array2[1]);
			int[] source = PvfCompiledTableHelpers.Integers(pvfCompiledTable, -1L, "[save point]");
			SavePoints = (from c in source.Chunk(3)
				where c.Length == 3
				select new SavePointEntry((byte)c[0], new Position(c[1], c[2]))).ToArray();
			if (SavePoints.Length == 0)
			{
				throw Bad("empty save points");
			}
			int[] source2 = PvfCompiledTableHelpers.Integers(pvfCompiledTable, -1L, "[named monster map pos]");
			NamedPositions = (from c in source2.Chunk(3)
				where c.Length == 3
				orderby c[0]
				select new Position(c[1], c[2])).ToArray();
			if (NamedPositions.Length != 3)
			{
				throw Bad("expected 3 named monster positions");
			}
			int[] source3 = PvfCompiledTableHelpers.Integers(pvfCompiledTable, -1L, "[buff map pos]");
			BuffPositions = (from c in source3.Chunk(3)
				where c.Length == 3
				orderby c[0]
				select new Position(c[1], c[2])).ToArray();
			int[] branchSource = PvfCompiledTableHelpers.Integers(pvfCompiledTable, -1L, "[branch path]");
			BranchPositions = (from c in branchSource.Chunk(3)
				where c.Length == 3
				orderby c[0]
				select new Position(c[1], c[2])).ToArray();
			int[] bookSource = PvfCompiledTableHelpers.Integers(pvfCompiledTable, -1L, "[book monster info]");
			Dictionary<uint, uint> bookMap = new Dictionary<uint, uint>();
			foreach (int[] pair in bookSource.Chunk(2))
			{
				if (pair.Length == 2 && pair[0] > 0 && pair[1] > 0)
				{
					bookMap[(uint)pair[0]] = (uint)pair[1];
				}
			}
			BookMonsterByNamed = bookMap;
			int[] scrollSource = PvfCompiledTableHelpers.Integers(pvfCompiledTable, -1L, "[scroll monster info]");
			ScrollMonsters = scrollSource.Where((int id) => id > 0).Select((int id) => (uint)id).Distinct().ToArray();
			int[] source4 = PvfCompiledTableHelpers.Integers(pvfCompiledTable, -1L, "[named monster weekly placing rotation]");
			NamedRotations = (from c in source4.Chunk(3)
				where c.Length == 3
				select c.Select((int id) => (uint)id).ToArray()).ToArray();
			if (NamedRotations.Length == 0)
			{
				throw Bad("empty named monster rotations");
			}
			int[] source5 = PvfCompiledTableHelpers.Integers(pvfCompiledTable, -1L, "[random buff passive index]");
			RandomBuffPassives = (from c in source5.Chunk(2)
				where c.Length == 2 && c[0] > 0
				select (uint)c[0]).ToArray();
			if (RandomBuffPassives.Length < 2)
			{
				throw Bad("random buff passives missing");
			}
			int[] source6 = PvfCompiledTableHelpers.Integers(pvfCompiledTable, -1L, "[named kill buff index]");
			NamedKillBuffs = (from c in source6.Chunk(2)
				where c.Length == 2 && c[1] > 0
				orderby c[0]
				select (uint)c[1]).ToArray();
			Warps = (from w in PvfAdventureBuilder.Warps(readOnlyList.ToArray())
				select new Warp(new Position(w.Item1, w.Item2), new Position(w.Item3, w.Item4))).ToArray();
			Drops = new PvfConquest115DropPool(readOnlyList, pvfCompiledTable, read("etc/dungeondroptablebygroup.etc"), findEquipment, findStackable, requireHighestEquipmentLevel: true);
			RulesHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
			{
				Ctp = pvfCompiledTable.Sha256,
				Dgn = readOnlyList.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text }).ToArray()
			})));
		}
	}

	public uint[] SelectNamedRotation(Random random)
	{
		return NamedRotations[random.Next(NamedRotations.Length)].ToArray();
	}

	public uint[] SelectWeeklyNamedRotation(DateTimeOffset now)
	{
		DateTimeOffset anchor = new DateTimeOffset(2026, 10, 22, 6, 0, 0, TimeSpan.FromHours(8));
		DateTimeOffset local = now.ToOffset(TimeSpan.FromHours(8));
		long totalDays = (long)Math.Floor((local - anchor).TotalDays);
		long weeks = totalDays >= 0 ? totalDays / 7 : (totalDays - 6) / 7;
		int len = NamedRotations.Length;
		int idx = (int)(((5L + weeks) % len + len) % len);
		return NamedRotations[idx].ToArray();
	}

	public (uint Buff0, uint Buff1) RollMemoryBuffs(Random random)
	{
		int num = random.Next(RandomBuffPassives.Length);
		int num2 = random.Next(RandomBuffPassives.Length - 1);
		if (num2 >= num)
		{
			num2++;
		}
		return (Buff0: RandomBuffPassives[num], Buff1: RandomBuffPassives[num2]);
	}

	public SavePointEntry? FindSavePoint(int x, int y)
	{
		return SavePoints.FirstOrDefault((SavePointEntry sp) => sp.Position.X == x && sp.Position.Y == y);
	}

	public Position SavePointPosition(byte index)
	{
		return SavePoints.FirstOrDefault((SavePointEntry sp) => sp.Index == index)?.Position ?? StartPos;
	}

	public uint BookMonsterFor(uint namedMonsterId)
	{
		return BookMonsterByNamed.TryGetValue(namedMonsterId, out uint bookId) ? bookId : 0u;
	}

	public bool IsScrollMonster(uint monsterId)
	{
		return Array.IndexOf(ScrollMonsters, monsterId) >= 0;
	}

	public bool IsBranchPosition(int x, int y)
	{
		return BranchPositions.Any((Position p) => p.X == x && p.Y == y);
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Zodiac Library catalog: " + detail);
	}
}
