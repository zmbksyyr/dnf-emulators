using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfDiregieCatalog
{
	public enum Dialect
	{
		Normal,
		Hard,
		Heroes,
		Single,
		Match
	}

	public sealed record Source(string Path, string Sha256, int Bytes);

	public sealed record Room(int Town, int Area);

	public sealed record Limits(int RaidMembers, int RaidParties, int StartMinimum, int DisconnectSeconds, int StartDelaySeconds, int WeeklyClearCount, int WeeklyRewardCount, int RetryItem, int RetryItemCount, Room Waiting, Room Recruiting);

	public sealed record Dungeon(int Index, int? MemberRetrySeconds, int? RetryGroup);

	public sealed record Field(string Name, IReadOnlyList<PvfCompiledCell> Cells, int Record, int Offset);

	public sealed record Rule(int TriggerRecord, int TriggerOffset, int BehaviorRecord, int BehaviorOffset, IReadOnlyList<Field> Conditions, IReadOnlyList<Field> Effects);

	public sealed record FinalClear(int Dungeon, IReadOnlyList<Field> Conditions, int TriggerRecord, int TriggerOffset);

	public sealed record Phase(int NativePhase, int MinimumDungeonClears, int CoinLimit, IReadOnlyList<Dungeon> Dungeons, IReadOnlyList<Rule> Program, IReadOnlyList<FinalClear> FinalClears);

	public sealed record Variant(Dialect Kind, Source Source, IReadOnlyList<Phase> Phases);

	public sealed record Timer(int Main, string Name, IReadOnlyDictionary<string, int> Subtypes);

	public const byte RaidId = 14;

	public const string Root = "contents/2025/delezie_of_plague/etc/";

	public const string NormalPath = "contents/2025/delezie_of_plague/etc/delezieraid.normal.ctp";

	public const string SymbolPath = "contents/2025/delezie_of_plague/etc/delezieraid.symbol.ctp";

	public const string TimerPath = "contents/2025/delezie_of_plague/etc/delezieraid.timer.ctp";

	public const string RewardPath = "contents/2025/delezie_of_plague/etc/delezieraidreward.ctp";

	public Limits Common { get; }

	public int? FieldDungeon { get; }

	public IReadOnlyDictionary<Dialect, Variant> Variants { get; }

	public IReadOnlyDictionary<string, int> Symbols { get; }

	public IReadOnlyDictionary<string, Timer> Timers { get; }

	public IReadOnlyList<int> RewardTimingCells { get; }

	public IReadOnlyList<Source> Sources { get; }

	public string Fingerprint { get; }

	public static string PathFor(Dialect kind)
	{
		return "contents/2025/delezie_of_plague/etc/delezieraid." + kind.ToString().ToLowerInvariant() + ".ctp";
	}

	public static string ObjectPathFor(Dialect kind)
	{
		return "contents/2025/delezie_of_plague/etc/delezieraid." + kind.ToString().ToLowerInvariant() + ".object.ctp";
	}

	public PvfDiregieCatalog(Func<string, PvfCompiledTable> compiled, Func<int, bool> dungeonExists)
	{
		Dictionary<string, PvfCompiledTable> tables = new Dictionary<string, PvfCompiledTable>(StringComparer.Ordinal);
		PvfCompiledTable table = Read("contents/2025/delezie_of_plague/etc/delezieraid.normal.ctp");
		int[] array = Numbers(Child(table, -1, "[RETRY ITEM]"));
		if (array == null || array.Length != 2 || array[0] <= 0 || array[1] <= 0)
		{
			throw Bad("Invalid Diregie retry item tuple");
		}
		Common = new Limits(Positive(One(table, -1, "[RAID MEMBER MAX]")), Positive(One(table, -1, "[RAID PARTY MAX]")), Positive(One(table, -1, "[RAID START MINIMUM MEMBER]")), Nonnegative(One(table, -1, "[DISCONN MEMBER WAIT TIME]")), Nonnegative(One(table, -1, "[START DELAY TIME]")), Nonnegative(One(table, -1, "[WEEKLY CLEAR COUNT]")), Nonnegative(One(table, -1, "[WEEKLY REWARD COUNT]")), array[0], array[1], RoomOf(table, "[WAITING ROOM]"), RoomOf(table, "[RECRUITING ROOM]"));
		FieldDungeon = OptionalOne(table, -1, "[FIELD DUNGEON INDEX]");
		if (Common.StartMinimum > Common.RaidMembers)
		{
			throw Bad("Diregie start minimum exceeds capacity");
		}
		Symbols = Pairs(Child(Read("contents/2025/delezie_of_plague/etc/delezieraid.symbol.ctp"), -1, "[SYMBOL]").Cells);
		PvfCompiledTable table2 = Read("contents/2025/delezie_of_plague/etc/delezieraid.timer.ctp");
		Dictionary<string, Timer> dictionary = new Dictionary<string, Timer>(StringComparer.Ordinal);
		foreach (PvfCompiledRecord item in Children(table2, -1, "[TIMER]"))
		{
			IReadOnlyDictionary<string, int> readOnlyDictionary = Pairs(Child(table2, item.Index, "[MAIN TYPE]").Cells);
			if (readOnlyDictionary.Count != 1)
			{
				throw Bad("Invalid Diregie timer main type");
			}
			KeyValuePair<string, int> keyValuePair = readOnlyDictionary.Single();
			IReadOnlyDictionary<string, int> subtypes = Pairs(Child(table2, item.Index, "[SUB TYPE]").Cells);
			if (!dictionary.TryAdd(keyValuePair.Key, new Timer(keyValuePair.Value, keyValuePair.Key, subtypes)))
			{
				throw Bad("Duplicate Diregie timer name");
			}
		}
		if (dictionary.Count == 0 || dictionary.Values.Select((Timer t) => t.Main).Distinct().Count() != dictionary.Count)
		{
			throw Bad("Invalid Diregie timer identity");
		}
		Timers = new ReadOnlyDictionary<string, Timer>(dictionary);
		RewardTimingCells = Array.AsReadOnly(Numbers(Child(Read("contents/2025/delezie_of_plague/etc/delezieraidreward.ctp"), -1, "[reward time info]")));
		Dictionary<Dialect, Variant> dictionary2 = new Dictionary<Dialect, Variant>();
		Dialect[] values = Enum.GetValues<Dialect>();
		foreach (Dialect dialect in values)
		{
			PvfCompiledTable table3 = Read(PathFor(dialect));
			Phase[] array2 = Children(table3, -1, "[PHASE]").Select((PvfCompiledRecord phase, int index) => PhaseOf(table3, phase, index, dungeonExists)).ToArray();
			if (array2.Length == 0)
			{
				throw Bad("Missing Diregie phase program");
			}
			dictionary2.Add(dialect, new Variant(dialect, new Source(table3.Path, table3.Sha256, table3.Bytes), Array.AsReadOnly(array2)));
		}
		Variants = new ReadOnlyDictionary<Dialect, Variant>(dictionary2);
		Sources = Array.AsReadOnly((from t in tables.Values.OrderBy((PvfCompiledTable t) => t.Path, StringComparer.Ordinal)
			select new Source(t.Path, t.Sha256, t.Bytes)).ToArray());
		Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", Sources.Select((Source s) => s.Path + ":" + s.Sha256))))).ToLowerInvariant();
		PvfCompiledTable Read(string path)
		{
			if (tables.TryGetValue(path, out PvfCompiledTable value))
			{
				return value;
			}
			PvfCompiledTable pvfCompiledTable = compiled(path);
			Validate(pvfCompiledTable, path);
			tables.Add(path, pvfCompiledTable);
			return pvfCompiledTable;
		}
	}

	public bool ContainsDungeon(int dungeon)
	{
		return Variants.Values.SelectMany((Variant v) => v.Phases).Any((Phase p) => p.Dungeons.Any((Dungeon d) => d.Index == dungeon) || p.FinalClears.Any((FinalClear c) => c.Dungeon == dungeon));
	}

	public bool MatchesTerminalClear(Dialect dialect, int nativePhase, int dungeon, IReadOnlyDictionary<int, int> authoritativeSymbols)
	{
		if (!Variants.TryGetValue(dialect, out Variant value) || nativePhase < 0 || nativePhase >= value.Phases.Count)
		{
			throw Bad("Unowned Diregie source phase");
		}
		foreach (FinalClear item in value.Phases[nativePhase].FinalClears.Where((FinalClear c) => c.Dungeon == dungeon))
		{
			bool flag = true;
			foreach (Field condition in item.Conditions)
			{
				if (!(condition.Name == "[ON CLEAR DUNGEON]"))
				{
					if (condition.Name != "[IF]" || condition.Cells.Count != 3 || !Value(condition.Cells[0], authoritativeSymbols, out var value2) || !Value(condition.Cells[2], authoritativeSymbols, out var value3))
					{
						flag = false;
						break;
					}
					flag = condition.Cells[1].Text switch
					{
						"[==]" => value2 == value3, 
						"[!=]" => value2 != value3, 
						"[<]" => value2 < value3, 
						"[<=]" => value2 <= value3, 
						"[>]" => value2 > value3, 
						"[>=]" => value2 >= value3, 
						_ => false, 
					};
					if (!flag)
					{
						break;
					}
				}
			}
			if (flag)
			{
				return true;
			}
		}
		return false;
	}

	private bool Value(PvfCompiledCell cell, IReadOnlyDictionary<int, int> values, out int value)
	{
		if (cell.Number.HasValue)
		{
			value = Integer(cell);
			return true;
		}
		value = 0;
		string text = cell.Text;
		if (text != null && Symbols.TryGetValue(text, out var value2))
		{
			return values.TryGetValue(value2, out value);
		}
		return false;
	}

	private static Phase PhaseOf(PvfCompiledTable table, PvfCompiledRecord phase, int nativePhase, Func<int, bool> exists)
	{
		int minimumDungeonClears = Nonnegative(One(table, phase.Index, "[MINIMAL DUNGEON CLEAR COUNT]"));
		int num = One(table, phase.Index, "[PHASE COIN LIMIT]");
		if (num < -1)
		{
			throw Bad("Invalid Diregie coin limit");
		}
		PvfCompiledRecord pvfCompiledRecord = Child(table, phase.Index, "[DUNGEONS]");
		Dungeon[] array = Children(table, pvfCompiledRecord.Index, "[DUNGEON INFO]").Select((PvfCompiledRecord row) =>
		{
			int num5 = Positive(One(table, row.Index, "[INDEX]"));
			if (!exists(num5))
			{
				throw Bad("Missing Diregie dungeon resource: " + num5);
			}
			int? num6 = OptionalOne(table, row.Index, "[MEMBER RETRY TIME]");
			int? num7 = OptionalOne(table, row.Index, "[RETRY TIME GROUP]");
			if (num6 < 0 || num7 < 0)
			{
				throw Bad("Invalid Diregie retry row");
			}
			return new Dungeon(num5, num6, num7);
		}).ToArray();
		PvfCompiledRecord[] array2 = Children(table, phase.Index, "[TRIGGER]").ToArray();
		PvfCompiledRecord[] array3 = Children(table, phase.Index, "[BEHAVIOR]").ToArray();
		if (array2.Length == 0 || array2.Length != array3.Length)
		{
			throw Bad("Unpaired Diregie program");
		}
		List<Rule> list = new List<Rule>();
		List<FinalClear> list2 = new List<FinalClear>();
		for (int num2 = 0; num2 < array2.Length; num2++)
		{
			PvfCompiledRecord pvfCompiledRecord2 = array2[num2];
			PvfCompiledRecord pvfCompiledRecord3 = array3[num2];
			if (pvfCompiledRecord2.Index >= pvfCompiledRecord3.Index || (num2 + 1 < array2.Length && pvfCompiledRecord3.Index >= array2[num2 + 1].Index))
			{
				throw Bad("Misordered Diregie program");
			}
			IReadOnlyList<Field> readOnlyList = Fields(table, pvfCompiledRecord2.Index);
			IReadOnlyList<Field> readOnlyList2 = Fields(table, pvfCompiledRecord3.Index);
			list.Add(new Rule(pvfCompiledRecord2.Index, pvfCompiledRecord2.Offset, pvfCompiledRecord3.Index, pvfCompiledRecord3.Offset, readOnlyList, readOnlyList2));
			if (!readOnlyList2.Any((Field e) => e.Name == "[CLEAR PHASE]"))
			{
				continue;
			}
			foreach (Field item in readOnlyList.Where((Field c) => c.Name == "[ON CLEAR DUNGEON]"))
			{
				int[] array4 = Numbers(item.Cells);
				foreach (int num4 in array4)
				{
					if (num4 <= 0 || !exists(num4))
					{
						throw Bad("Missing Diregie terminal dungeon");
					}
					list2.Add(new FinalClear(num4, readOnlyList, pvfCompiledRecord2.Index, pvfCompiledRecord2.Offset));
				}
			}
		}
		return new Phase(nativePhase, minimumDungeonClears, num, Array.AsReadOnly(array), list.AsReadOnly(), list2.AsReadOnly());
	}

	private static IReadOnlyList<Field> Fields(PvfCompiledTable table, int parent)
	{
		return Array.AsReadOnly((from r in table.Records
			where r.Parent == parent
			orderby r.Index
			select new Field(r.Name, Array.AsReadOnly(r.Cells.ToArray()), r.Index, r.Offset)).ToArray());
	}

	private static Room RoomOf(PvfCompiledTable table, string name)
	{
		int[] array = Numbers(Child(table, -1, name));
		if (array == null || array.Length != 2 || array[0] <= 0 || array[1] < 0)
		{
			throw Bad("Invalid Diregie room tuple");
		}
		return new Room(array[0], array[1]);
	}

	private static IEnumerable<PvfCompiledRecord> Children(PvfCompiledTable table, int parent, string name)
	{
		return from r in table.Records
			where r.Parent == parent && r.Name == name
			orderby r.Index
			select r;
	}

	private static PvfCompiledRecord Child(PvfCompiledTable table, int parent, string name)
	{
		PvfCompiledRecord[] array = Children(table, parent, name).ToArray();
		if (array.Length != 1)
		{
			throw Bad("Missing or ambiguous Diregie field: " + name);
		}
		return array[0];
	}

	private static int One(PvfCompiledTable table, int parent, string name)
	{
		int[] array = Numbers(Child(table, parent, name));
		if (array != null && array.Length == 1)
		{
			return array[0];
		}
		throw Bad("Invalid Diregie scalar: " + name);
	}

	private static int? OptionalOne(PvfCompiledTable table, int parent, string name)
	{
		if (!Children(table, parent, name).Any())
		{
			return null;
		}
		return One(table, parent, name);
	}

	private static int[] Numbers(PvfCompiledRecord row)
	{
		return Numbers(row.Cells);
	}

	private static int[] Numbers(IEnumerable<PvfCompiledCell> cells)
	{
		return cells.Select(Integer).ToArray();
	}

	private static int Integer(PvfCompiledCell cell)
	{
		double? number = cell.Number;
		if (number.HasValue)
		{
			double valueOrDefault = number.GetValueOrDefault();
			if (double.IsFinite(valueOrDefault) && valueOrDefault >= -2147483648.0 && valueOrDefault <= 2147483647.0 && valueOrDefault == Math.Truncate(valueOrDefault))
			{
				return (int)valueOrDefault;
			}
		}
		throw Bad("Nonintegral Diregie numeric cell");
	}

	private static IReadOnlyDictionary<string, int> Pairs(IReadOnlyList<PvfCompiledCell> cells)
	{
		if (cells.Count == 0 || cells.Count % 2 != 0)
		{
			throw Bad("Truncated Diregie named ID pairs");
		}
		Dictionary<string, int> dictionary = new Dictionary<string, int>(StringComparer.Ordinal);
		int num = 0;
		while (num < cells.Count)
		{
			int num2 = Integer(cells[num]);
			if (num2 >= 0)
			{
				string text = cells[num + 1].Text;
				if (text != null && text.Length > 0 && dictionary.TryAdd(text, num2))
				{
					num += 2;
					continue;
				}
			}
			throw Bad("Invalid Diregie named ID pair");
		}
		if (dictionary.Values.Distinct().Count() != dictionary.Count)
		{
			throw Bad("Duplicate Diregie named ID");
		}
		return new ReadOnlyDictionary<string, int>(dictionary);
	}

	private static void Validate(PvfCompiledTable table, string path)
	{
		if (table.Path != path || table.Bytes <= 0 || table.Sha256.Length != 64 || table.Sha256.Any((char c) => !Uri.IsHexDigit(c)) || table.Records.Length == 0)
		{
			throw Bad("Unowned Diregie compiled-table identity");
		}
		PvfCompiledRecord[] records = table.Records;
		foreach (PvfCompiledRecord pvfCompiledRecord in records)
		{
			if (pvfCompiledRecord.Index < 0 || pvfCompiledRecord.Index >= table.Records.Length || (object)pvfCompiledRecord != table.Records[pvfCompiledRecord.Index] || pvfCompiledRecord.Parent < -1 || pvfCompiledRecord.Parent >= pvfCompiledRecord.Index || pvfCompiledRecord.Offset < 0 || pvfCompiledRecord.Offset >= table.Bytes)
			{
				throw Bad("Invalid Diregie compiled record ownership");
			}
			PvfCompiledReference[] references = pvfCompiledRecord.References;
			foreach (PvfCompiledReference pvfCompiledReference in references)
			{
				ulong[] records2 = pvfCompiledReference.Records;
				foreach (ulong num4 in records2)
				{
					if (num4 >= (ulong)table.Records.Length || table.Records[num4].Parent != pvfCompiledRecord.Index || table.Records[num4].Name != pvfCompiledReference.Name)
					{
						throw Bad("Invalid Diregie compiled reference ownership");
					}
				}
			}
		}
	}

	private static int Nonnegative(int value)
	{
		if (value < 0)
		{
			throw Bad("Negative Diregie limit");
		}
		return value;
	}

	private static int Positive(int value)
	{
		if (value <= 0)
		{
			throw Bad("Nonpositive Diregie identity/capacity");
		}
		return value;
	}

	private static InvalidDataException Bad(string message)
	{
		return new InvalidDataException(message);
	}
}
