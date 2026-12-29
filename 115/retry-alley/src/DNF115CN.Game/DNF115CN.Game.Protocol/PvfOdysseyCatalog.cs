using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfOdysseyCatalog
{
	public sealed record Reward(uint Item, uint Count, byte? EquipmentGrade = null);

	public sealed record Chapter(int Number, uint[] Dungeons, Reward[] Rewards)
	{
		public uint Final => Dungeons[^1];
	}

	public sealed record Node(uint Town, uint Area, ushort X, ushort Y, uint[] Dungeons);

	public sealed record Branch(byte Level, int Job, ushort Quest, int Unknown);

	public const string GrowthPath = "contents/2026/aradodyssey/etc/aradodyssey.etc";

	public const string JournalPath = "contents/2026/aradodyssey/etc/aradodysseyjournal.cos";

	public IReadOnlyDictionary<uint, byte> EntryLevels { get; }

	public IReadOnlyDictionary<uint, byte> ClearLevels { get; }

	public IReadOnlyDictionary<byte, uint> Gifts { get; }

	public IReadOnlyDictionary<byte, string[]> Actions { get; }

	public IReadOnlyDictionary<byte, ushort[]> ClearQuests { get; }

	public ushort[] RemoveClearQuests { get; }

	public ushort[] ShownQuests { get; }

	public (uint Town, int Area)[] BannedTownAreas { get; }

	public uint[] BannedWorldMaps { get; }

	public Branch[] Branches { get; }

	public Chapter[] Chapters { get; }

	public Node[] Nodes { get; }

	public uint[] EnterableDungeons { get; }

	public uint[] ChannelTypes { get; }

	public Reward[] Creation { get; }

	public uint HonorBox { get; }

	public byte MaximumLevel { get; }

	public int MaximumCharacters { get; }

	public int MonthlyCharacters { get; }

	public int AdventurerLevel { get; }

	public PvfOdysseyCatalog(PvfGameContent content)
		: this(content.Documents.Tokens("contents/2026/aradodyssey/etc/aradodyssey.etc"), content.Documents.Tokens("contents/2026/aradodyssey/etc/aradodysseyjournal.cos"), (uint id) => content.Items.FindStackable(id))
	{
	}

	public PvfOdysseyCatalog(JsonElement growth, JsonElement journal, Func<uint, PvfContentRecord?> findItem)
	{
		JsonElement[] tokens = growth.EnumerateArray().ToArray();
		JsonElement[] tokens2 = journal.EnumerateArray().ToArray();
		EntryLevels = PairMap(Block(tokens, "[dungeon list by level]"), reverse: true);
		ClearLevels = PairMap(Block(tokens, "[grow up level on dungeon clear]"), reverse: false);
		MaximumLevel = ClearLevels.Values.Max();
		if (EntryLevels.Count == 0 || !EntryLevels.Keys.ToHashSet().SetEquals(ClearLevels.Keys) || EntryLevels.Any((KeyValuePair<uint, byte> p) => ClearLevels[p.Key] <= p.Value))
		{
			throw new InvalidDataException("Invalid Odyssey growth path");
		}
		JsonElement[] array;
		List<Branch> list;
		byte b;
		checked
		{
			Gifts = Pairs(Block(tokens, "[reward info]")).ToDictionary(((int First, int Second) p) => (byte)p.First, ((int First, int Second) p) => (uint)p.Second);
			Actions = Split(Block(tokens, "[level action]"), "[action data]", "[/action data]").ToDictionary((JsonElement[] row) => (byte)row[0][1].GetInt32(), (JsonElement[] row) => (from t in row.Skip(1)
				select t[1].GetString()).ToArray());
			ClearQuests = Split(Block(tokens, "[quest clear]"), "[level]", "[/level]").ToDictionary((JsonElement[] row) => (byte)row[0][1].GetInt32(), (JsonElement[] row) => Numbers(row.Skip(1)).Select(Quest).ToArray());
			RemoveClearQuests = Numbers(Block(tokens, "[remove clear quest]")).Select(Quest).ToArray();
			ShownQuests = Numbers(Block(tokens, "[show quest]")).Select(Quest).ToArray();
			BannedTownAreas = (from p in Pairs(Block(tokens, "[ban town area]"))
				select (Id(p.First), Second: p.Second)).ToArray();
			BannedWorldMaps = Numbers(Block(tokens, "[ban world map]")).Select(Id).ToArray();
			array = Block(tokens, "[branch quest]");
			list = new List<Branch>();
			b = 0;
		}
		for (int num = 0; num < array.Length; num++)
		{
			if (Tag(array[num], "[level]"))
			{
				b = checked((byte)array[++num][1].GetInt32());
			}
			if (Tag(array[num], "[quest list by job]"))
			{
				int num2 = Array.FindIndex(array, num + 1, (JsonElement t) => Tag(t, "[/quest list by job]"));
				if (num2 < 0)
				{
					throw new InvalidDataException("Unclosed Odyssey branch quests");
				}
				int[] array2 = Numbers(array[(num + 1)..num2]);
				if (b == 0 || array2.Length % 3 != 0)
				{
					throw new InvalidDataException("Invalid Odyssey branch quests");
				}
				for (int num3 = 0; num3 < array2.Length; num3 += 3)
				{
					list.Add(new Branch(b, array2[num3], Quest(array2[num3 + 1]), array2[num3 + 2]));
				}
				num = num2;
			}
		}
		Branches = list.ToArray();
		EnterableDungeons = Numbers(Block(tokens, "[enterable dungeon]")).Select(Id).ToArray();
		ChannelTypes = Numbers(Block(tokens, "[odyssey connectable channel type]")).Select(Id).ToArray();
		JsonElement[] tokens3 = Block(tokens, "[condition]");
		MaximumCharacters = Scalar(tokens3, "[max creation count]");
		MonthlyCharacters = Scalar(tokens3, "[max monthly creation count]");
		AdventurerLevel = Scalar(tokens3, "[adventurer level]");
		if (MaximumCharacters < 1 || MonthlyCharacters < 1 || AdventurerLevel < 1)
		{
			throw new InvalidDataException("Invalid Odyssey creation conditions");
		}
		HonorBox = Id(Scalar(Block(tokens, "[complete reward info]"), "[reward]"));
		if ((object)findItem(HonorBox) == null)
		{
			throw new InvalidDataException("Missing Odyssey honor box");
		}
		PvfContentRecord pvfContentRecord = findItem(Id(Scalar(Block(tokens, "[create reward]"), "[reward data]"))) ?? throw new InvalidDataException("Missing Odyssey creation package");
		PvfSelectionTable pvfSelectionTable = new PvfSelectionTable(pvfContentRecord);
		if (pvfSelectionTable.SelectionCount != 0 || pvfSelectionTable.Categories.Length != 1)
		{
			throw new InvalidDataException("Odyssey creation package is not fixed");
		}
		Creation = new Reward[1]
		{
			new Reward(checked((uint)pvfContentRecord.Id), 1u)
		};
		Chapters = Split(tokens2, "[chapter]").Select((JsonElement[] row, int i) => new Chapter(i + 1, (from p in row.Select((JsonElement t, int j) => (t: t, j: j))
			where Tag(p.t, "[index]")
			select Id(row[p.j + 1][1].GetInt32())).ToArray(), (from p in Pairs(Block(row, "[reward]"))
			select new Reward(Id(p.First), Id(p.Second))).ToArray())).ToArray();
		uint[] array3 = Chapters.SelectMany((Chapter c) => c.Dungeons).ToArray();
		if (Chapters.Any((Chapter c) => c.Dungeons.Length == 0 || c.Rewards.Length == 0) || array3.Distinct().Count() != array3.Length || !array3.ToHashSet().SetEquals(ClearLevels.Keys))
		{
			throw new InvalidDataException("Odyssey journal and growth disagree");
		}
		Nodes = Split(tokens2, "[node]", "[/node]").Select(delegate(JsonElement[] row)
		{
			int num4 = Array.FindIndex(row, (JsonElement t) => Tag(t, "[teleport info]"));
			if (num4 < 0 || num4 + 4 >= row.Length)
			{
				throw new InvalidDataException("Missing Odyssey journal destination");
			}
			return new Node(Id(row[num4 + 1][1].GetInt32()), checked((uint)row[num4 + 2][1].GetInt32()), checked((ushort)row[num4 + 3][1].GetInt32()), checked((ushort)row[num4 + 4][1].GetInt32()), (from p in row.Select((JsonElement t, int j) => (t: t, j: j))
				where Tag(p.t, "[index]")
				select Id(row[p.j + 1][1].GetInt32())).ToArray());
		}).ToArray();
	}

	public ushort[] QuestsAt(byte level, byte job, byte growth)
	{
		return ClearQuests.Where<KeyValuePair<byte, ushort[]>>((KeyValuePair<byte, ushort[]> p) => p.Key <= level).SelectMany((KeyValuePair<byte, ushort[]> p) => p.Value).Except(RemoveClearQuests)
			.Except(from b in Branches
				where b.Level <= level && (b.Job == -1 || b.Job == job)
				select b.Quest)
			.Distinct()
			.Order()
			.ToArray();
	}

	public bool CanAccept(CharacterRecord character, ushort quest)
	{
		if (character.IsOdyssey && !ShownQuests.Contains(quest))
		{
			return Branches.Any((Branch b) => b.Quest == quest && b.Level <= character.Level && (b.Job == -1 || b.Job == character.Job));
		}
		return true;
	}

	public bool CanEnterTown(CharacterRecord character, uint town, uint area)
	{
		if (character.IsOdyssey)
		{
			return !BannedTownAreas.Any(((uint Town, int Area) b) => b.Town == town && (b.Area == -1 || b.Area == area));
		}
		return true;
	}

	public Node? Destination(uint town, uint area, IReadOnlySet<uint> completed)
	{
		Node[] nodes = Nodes;
		foreach (Node node in nodes)
		{
			if (node.Town == town && node.Area == area)
			{
				return node;
			}
			if (node.Dungeons.Any((uint id) => !completed.Contains(id)))
			{
				return null;
			}
		}
		return null;
	}

	private static bool Tag(JsonElement token, string tag)
	{
		if (token[0].GetInt32() == 3)
		{
			return token[1].GetString() == tag;
		}
		return false;
	}

	private static int[] Numbers(IEnumerable<JsonElement> tokens)
	{
		return tokens.Select(delegate(JsonElement t)
		{
			if (t[0].GetInt32() != 0)
			{
				throw new InvalidDataException("Non-numeric Odyssey row");
			}
			return t[1].GetInt32();
		}).ToArray();
	}

	private static uint Id(int value)
	{
		if (value <= 0)
		{
			throw new InvalidDataException("Empty Odyssey reference");
		}
		return checked((uint)value);
	}

	private static ushort Quest(int value)
	{
		if (value <= 0 || value >= 65535)
		{
			throw new InvalidDataException("Invalid Odyssey quest");
		}
		return (ushort)value;
	}

	private static int Scalar(JsonElement[] tokens, string tag)
	{
		int num = Array.FindIndex(tokens, (JsonElement t) => Tag(t, tag));
		if (num < 0 || num + 1 >= tokens.Length || tokens[num + 1][0].GetInt32() != 0)
		{
			throw new InvalidDataException("Missing Odyssey scalar " + tag);
		}
		return tokens[num + 1][1].GetInt32();
	}

	private static JsonElement[] Block(JsonElement[] tokens, string tag)
	{
		int num = Array.FindIndex(tokens, (JsonElement t) => Tag(t, tag));
		int num2 = ((num < 0) ? (-1) : Array.FindIndex(tokens, num + 1, (JsonElement t) => Tag(t, "[/" + tag.Substring(1))));
		if (num2 < 0)
		{
			throw new InvalidDataException("Missing Odyssey section " + tag);
		}
		return tokens[(num + 1)..num2];
	}

	private static IEnumerable<JsonElement[]> Split(JsonElement[] tokens, string tag, string? close = null)
	{
		for (int i = 0; i < tokens.Length; i++)
		{
			if (Tag(tokens[i], tag))
			{
				int end = Array.FindIndex(tokens, i + 1, (JsonElement t) => Tag(t, close ?? tag));
				if (end < 0 && close != null)
				{
					throw new InvalidDataException("Unclosed Odyssey section " + tag);
				}
				if (end < 0)
				{
					end = tokens.Length;
				}
				yield return tokens[(i + 1)..end];
				i = ((close == null) ? (end - 1) : end);
			}
		}
	}

	private static IEnumerable<(int First, int Second)> Pairs(JsonElement[] tokens)
	{
		int[] values = Numbers(tokens);
		if (values.Length % 2 != 0)
		{
			throw new InvalidDataException("Incomplete Odyssey pairs");
		}
		for (int i = 0; i < values.Length; i += 2)
		{
			yield return (First: values[i], Second: values[i + 1]);
		}
	}

	private static Dictionary<uint, byte> PairMap(JsonElement[] tokens, bool reverse)
	{
		return Pairs(tokens).ToDictionary(delegate((int First, int Second) p)
		{
			int value;
			if (!reverse)
			{
				(value, _) = p;
			}
			else
			{
				value = p.Second;
			}
			return Id(value);
		}, delegate((int First, int Second) p)
		{
			int num;
			if (reverse)
			{
				(num, _) = p;
			}
			else
			{
				num = p.Second;
			}
			return checked((byte)num);
		});
	}
}
