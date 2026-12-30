using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfCastleCatalog
{
	public sealed record Cell(int X, int Y);

	public sealed record Area(int Town, int Index, int X, int Y);

	public sealed record Attribute(int Id, string Type, string Name, int NativeFourth, byte Steps, PvfToken[] Values, string Title, string Description);

	public sealed record Count(string Type, string Name, int Quantity);

	public sealed record ObjectRule(int Attribute, int Object, int Effect, string Name, string Slot, string Title);

	public sealed record Named(string Name, Cell Cell, int Monster, int[] NativeTail);

	public sealed record Destination(string Name, Cell Cell, short X, short Y);

	public sealed record MapCell(Cell Cell, int Doors, int[] Choices);

	public const string Path = "contents/2022/destroyedcastleofdead/etc/castleofdead.cos";

	public const string WarpPath = "contents/2022/destroyedcastleofdead/etcpassiveobject/moveto/action/fixed_movetobacky_basic.act";

	public const string TicketContent = "DESTROYED CASTLE OF DEAD";

	public IReadOnlyDictionary<int, Attribute> Attributes { get; }

	public IReadOnlyList<Count> Counts { get; }

	public IReadOnlyDictionary<int, ObjectRule> Objects { get; }

	public IReadOnlyList<Named> NamedMonsters { get; }

	public IReadOnlyList<Destination> Destinations { get; }

	public IReadOnlyList<Cell> RewardCells { get; }

	public IReadOnlyList<Cell> SpecialCells { get; }

	public IReadOnlyList<MapCell> Maps { get; }

	public PvfHigherDungeonAdmission Admission { get; }

	public PvfDungeonSpecialRewardCatalog Rewards { get; }

	public int Dungeon { get; }

	public string DungeonPath { get; }

	public Cell Start { get; }

	public Cell Boss { get; }

	public int MinimumLevel { get; }

	public int BasisLevel { get; }

	public int[] Difficulties { get; }

	public Area Recruiting { get; }

	public Area Waiting { get; }

	public int TimeLimit { get; }

	public int StartSeconds { get; }

	public int DisconnectSeconds { get; }

	public int[] RetrySeconds { get; }

	public int MovieSeconds { get; }

	public int Fatigue { get; }

	public int RequiredQuest { get; }

	public int RewardMonster { get; }

	public int LaserObject { get; }

	public string Fingerprint { get; }

	public PvfCastleCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve, PvfHigherDungeonAdmission admission)
	{
		PvfCastleCatalog pvfCastleCatalog = this;
		Admission = admission;
		SortedDictionary<string, IReadOnlyList<PvfToken>> sources = new SortedDictionary<string, IReadOnlyList<PvfToken>>(StringComparer.Ordinal);
		IReadOnlyList<PvfToken> script = Read("contents/2022/destroyedcastleofdead/etc/castleofdead.cos");
		Attributes = (from r in Rows("attribute list", 10)
			select new Attribute(Int(r[0]), Text(r[1]), Text(r[2]), Int(r[3]), checked((byte)Int(r[4])), r[5..8], Text(r[8]), Text(r[9]))).ToDictionary((Attribute a) => a.Id);
		Counts = (from r in Rows("attribute count", 3)
			select new Count(Text(r[0]), Text(r[1]), Int(r[2]))).ToArray();
		Objects = (from r in Rows("attribute object index", 6)
			select new ObjectRule(Int(r[0]), Int(r[1]), Int(r[2]), Text(r[3]), Text(r[4]), Text(r[5]))).ToDictionary((ObjectRule o) => o.Attribute);
		NamedMonsters = (from r in Rows("named monster grid", 8)
			select new Named(Text(r[0]), new Cell(Int(r[1]), Int(r[2])), Int(r[3]), r[4..].Select(Int).ToArray())).ToArray();
		RewardCells = (from r in Rows("reward grid", 2)
			select new Cell(Int(r[0]), Int(r[1]))).ToArray();
		SpecialCells = (from r in Rows("special buff grid", 2)
			select new Cell(Int(r[0]), Int(r[1]))).ToArray();
		Recruiting = Position("recruiting area");
		Waiting = Position("party waiting area");
		TimeLimit = Number("dungeon clear limit time");
		StartSeconds = Number("start time");
		DisconnectSeconds = Number("disconn member wait time");
		RetrySeconds = PvfSpecialFields.Integers(script, "retry dungeon time");
		MovieSeconds = Number("success movie time");
		Fatigue = Number("need fatigue");
		RequiredQuest = Number("cleared quest index");
		RewardMonster = Number("reward monster index");
		LaserObject = Number("dungeon laser object");
		Dungeon = Number("dungeon index");
		DungeonPath = resolve("dungeon", Dungeon);
		IReadOnlyList<PvfToken> dungeon = Read(DungeonPath);
		MinimumLevel = PvfSpecialFields.Integer(dungeon, "minimum required level");
		BasisLevel = PvfSpecialFields.Integer(dungeon, "basis level");
		int[] array = PvfSpecialFields.Integers(dungeon, "difficulty level");
		if (array.Length == 0 || array.Any((int num3) => (num3 < 0 || num3 > 1) ? true : false) || PvfSpecialFields.Text(dungeon, "dungeon type") != "destroyed castle of dead")
		{
			throw Bad("dungeon type/difficulty");
		}
		Difficulties = (from p in array.Select((int n, int i) => (n: n, i: i))
			where p.n == 1
			select p.i).ToArray();
		Start = BoardCell("start map");
		Boss = BoardCell("boss map");
		int[] array2 = PvfSpecialFields.Integers(dungeon, "size");
		string[] array3 = (from s in PvfSpecialFields.Text(dungeon, "greed").Split('\n')
			where !string.IsNullOrWhiteSpace(s)
			select new string(s.Where((char c) => !char.IsWhiteSpace(c)).ToArray())).ToArray();
		if (array2 == null || array2.Length != 2 || array2[0] != 4 || array2[1] != 5 || array3.Length != 5 || array3.Any((string s) => s.Length != 8 || Enumerable.Range(0, 4).Any(delegate(int x)
		{
			bool flag4 = s[2 * x] != s[2 * x + 1];
			if (!flag4)
			{
				char c = s[2 * x];
				bool flag5 = ((c < 'A' || c > 'P') ? true : false);
				flag4 = flag5;
			}
			return flag4;
		})))
		{
			throw Bad("door grid");
		}
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(dungeon, "map specification");
		List<MapCell> list = new List<MapCell>();
		int num = 0;
		while (num < readOnlyList.Count)
		{
			string text = Text(readOnlyList[num++]);
			if ((!(text == "map") && !(text == "boss")) || 1 == 0)
			{
				throw Bad("map kind");
			}
			List<int> list2 = new List<int>();
			while (num < readOnlyList.Count && readOnlyList[num].IsInteger)
			{
				list2.Add(Int(readOnlyList[num++]));
			}
			bool flag = list2.Count < 3;
			if (!flag)
			{
				int num2 = list2[0];
				bool flag2 = ((num2 < 0 || num2 > 3) ? true : false);
				flag = flag2;
			}
			bool flag3 = flag;
			if (!flag3)
			{
				int num2 = list2[1];
				bool flag2 = ((num2 < 0 || num2 > 4) ? true : false);
				flag3 = flag2;
			}
			if (flag3 || list2.Skip(2).Any((int n) => n <= 0))
			{
				throw Bad("map choices");
			}
			list.Add(new MapCell(new Cell(list2[0], list2[1]), array3[list2[1]][list2[0] * 2] - 65, list2.Skip(2).ToArray()));
		}
		if (list.Count != 20 || list.Select((MapCell m) => m.Cell).Distinct().Count() != 20)
		{
			throw Bad("missing or repeated map cells");
		}
		Maps = list;
		Destinations = (from s in PvfTokens.Sections(Read("contents/2022/destroyedcastleofdead/etcpassiveobject/moveto/action/fixed_movetobacky_basic.act"), quotedLabels: false)
			where s.Name == "update var" && s.Values.Count == 9 && (s.Values[0].Text?.StartsWith("MOVE_TO_", StringComparison.Ordinal) ?? false)
			select s).Select(delegate(PvfSection s)
		{
			Dictionary<string, int> dictionary = s.Values.Skip(1).Chunk(2).ToDictionary((PvfToken[] r) => Text(r[0]), (PvfToken[] r) => int.Parse(Text(r[1]), CultureInfo.InvariantCulture));
			return checked(new Destination(Text(s.Values[0]), new Cell(dictionary["o:move_to_x"], dictionary["o:move_to_y"]), (short)dictionary["o:dest_pos_x"], (short)dictionary["o:dest_pos_y"]));
		}).ToArray();
		Rewards = new PvfDungeonSpecialRewardCatalog(Read("etc/dungeonspecialreward.etc"));
		int[] difficulties = Difficulties;
		foreach (int d in difficulties)
		{
			admission.Tickets("DESTROYED CASTLE OF DEAD", d);
			admission.MinimumFame(Dungeon, d);
			if (!Rewards.Dungeons.TryGetValue(Dungeon, out PvfDungeonSpecialRewardCatalog.Dungeon value) || value.Roots.Where((PvfDungeonSpecialRewardCatalog.Root r) => r.Kind == 0 && r.Difficulty == d && r.Subselector == 0).Sum((Func<PvfDungeonSpecialRewardCatalog.Root, long>)((PvfDungeonSpecialRewardCatalog.Root r) => r.Weight)) <= 0)
			{
				throw Bad("missing normal reward pool");
			}
		}
		if (Dungeon <= 0 || TimeLimit <= 0 || MinimumLevel < 1 || BasisLevel < 1 || RetrySeconds.Length == 0 || RetrySeconds.Any((int n) => n < 0) || Counts.Any((Count c) => c.Quantity < 0 || !pvfCastleCatalog.Attributes.Values.Any((Attribute a) => a.Type == c.Type && a.Name == c.Name)) || Attributes.Values.Any((Attribute a) => a.Id <= 0 || a.Values.Any((PvfToken t) => !t.IsInteger && t.Kind != 2)) || Attributes.Values.Count((Attribute a) => a.Type == "start") != 1 || Attributes.Values.Count((Attribute a) => a.Type == "boss") != 1 || Attributes.Values.Count((Attribute a) => a.Type == "reward") != 1 || Attributes.Values.Where((Attribute a) => a.Type == "named").Any((Attribute a) => !pvfCastleCatalog.NamedMonsters.Any((Named n) => n.Name == a.Name && pvfCastleCatalog.Destinations.Any((Destination destination) => destination.Cell == n.Cell))) || !Destinations.Any((Destination destination) => destination.Name == "MOVE_TO_BOSS" && destination.Cell == pvfCastleCatalog.Boss) || RewardCells.Concat(SpecialCells).Append(Start).Append(Boss)
			.Distinct()
			.Count() != RewardCells.Count + SpecialCells.Count + 2 || RewardCells.Concat(SpecialCells).Any(delegate(Cell c)
		{
			int x = c.X;
			bool flag4 = ((x < 0 || x > 3) ? true : false);
			bool flag5 = flag4;
			if (!flag5)
			{
				int y = c.Y;
				bool flag6 = ((y < 0 || y > 3) ? true : false);
				flag5 = flag6;
			}
			return flag5;
		}))
		{
			throw Bad("linked mechanics");
		}
		Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(admission.Fingerprint + "\n" + string.Join("\n", sources.SelectMany<KeyValuePair<string, IReadOnlyList<PvfToken>>, string>((KeyValuePair<string, IReadOnlyList<PvfToken>> s) => new string[1] { s.Key }.Concat(s.Value.Select((PvfToken t) => $"{t.Kind}|{t.Bits}|{t.Text}"))))))).ToLowerInvariant();
		Cell BoardCell(string tag)
		{
			int[] array4 = PvfSpecialFields.Integers(dungeon, tag);
			if (array4 != null && array4.Length == 2)
			{
				int num3 = array4[0];
				if (num3 >= 0 && num3 < 4)
				{
					int num4 = array4[1];
					if (num4 >= 0 && num4 < 4)
					{
						return new Cell(array4[0], array4[1]);
					}
				}
			}
			throw Bad(tag);
		}
		static int Int(PvfToken t)
		{
			if (!t.IsInteger)
			{
				throw Bad("noninteger field");
			}
			return t.Bits;
		}
		int Number(string name)
		{
			int num3 = PvfSpecialFields.Integer(script, name);
			if (num3 < 0)
			{
				throw Bad(name);
			}
			return num3;
		}
		Area Position(string name)
		{
			int[] array4 = PvfSpecialFields.Integers(script, name);
			if (array4 == null || array4.Length != 4 || array4[0] <= 0 || array4[1] < 0 || array4[2] < 0 || array4[3] < 0)
			{
				throw Bad(name);
			}
			return new Area(array4[0], array4[1], array4[2], array4[3]);
		}
		IReadOnlyList<PvfToken> Read(string path)
		{
			if (!sources.TryGetValue(path, out IReadOnlyList<PvfToken> value2))
			{
				return sources[path] = read(path);
			}
			return value2;
		}
		PvfToken[][] Rows(string name, int width)
		{
			IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Field(script, name);
			if (readOnlyList2.Count <= 0 || readOnlyList2.Count % width != 0)
			{
				throw Bad(name);
			}
			return readOnlyList2.Chunk(width).ToArray();
		}
		static string Text(PvfToken t)
		{
			if (t.Kind != 3)
			{
				string text2 = t.Text;
				if (text2 != null && text2.Length > 0)
				{
					return text2;
				}
			}
			throw Bad("missing text");
		}
	}

	public Named Arena(int attribute)
	{
		if (!Attributes.TryGetValue(attribute, out Attribute a) || !(a.Type == "named"))
		{
			throw Bad("not a named entrance");
		}
		return NamedMonsters.Single((Named n) => n.Name == a.Name);
	}

	private static InvalidDataException Bad(string field)
	{
		return new InvalidDataException("Invalid CN destroyed castle: " + field);
	}
}
