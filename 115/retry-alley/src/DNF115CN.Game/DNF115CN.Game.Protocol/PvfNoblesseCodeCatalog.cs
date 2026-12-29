using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfNoblesseCodeCatalog
{
	public enum Kind
	{
		None,
		Boss,
		Named,
		Normal,
		Event,
		Mission
	}

	public sealed record Place(int Town, int Area);

	public sealed record Entrance(int Difficulty, int Fatigue, int Seconds);

	public sealed record Node(int Id, int Phase, int Map, string MapPath, Kind? FixedKind, int FixedValue, int[] Destinations, bool Visible);

	public sealed record Encounter(int Object, int Dungeon, string Path, bool Final, bool Major, int Seconds, int NativeTimeoutMode);

	public sealed record Event(int Id, string Type, int[] Values, int Object, int? Alternate, int AlternateChance);

	public sealed record Weighted(int Value, int Weight);

	public sealed record Count(Kind Kind, int Quantity);

	public sealed record Phase(int Id, Weighted[] Formations, IReadOnlyDictionary<Kind, int[]> Pools);

	public sealed record Formation(int Area, Kind Kind, int Value);

	public const string Path = "contents/2022/noblessecode/etc/noblessecode.etc";

	public const string WorldmapPath = "worldmap/noblessecode.wdm";

	public const string TicketContent = "NOBLESSE CODE";

	public Place Recruiting { get; }

	public Place Waiting { get; }

	public int MinimumLevel { get; }

	public int PrepareSeconds { get; }

	public int DisconnectSeconds { get; }

	public int SuccessMovieSeconds { get; }

	public int FailureMovieSeconds { get; }

	public int RewardSeconds { get; }

	public int[] MoveRecoveryRates { get; }

	public IReadOnlyDictionary<int, Entrance> Entrances { get; }

	public IReadOnlyDictionary<int, Node> Nodes { get; }

	public IReadOnlyDictionary<int, Encounter> Encounters { get; }

	public IReadOnlyDictionary<int, Event> Events { get; }

	public IReadOnlyDictionary<int, Phase> Phases { get; }

	public IReadOnlyDictionary<int, Count[]> Formations { get; }

	public IReadOnlyDictionary<int, Weighted[]> MainRewardSlots { get; }

	public IReadOnlyDictionary<int, Weighted[]> CompanionRewardSlots { get; }

	public PvfHigherDungeonAdmission Admission { get; }

	public string Fingerprint { get; }

	public PvfNoblesseCodeCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve, PvfHigherDungeonAdmission admission)
	{
		PvfNoblesseCodeCatalog pvfNoblesseCodeCatalog = this;
		Admission = admission;
		SortedDictionary<string, IReadOnlyList<PvfToken>> sources = new SortedDictionary<string, IReadOnlyList<PvfToken>>(StringComparer.Ordinal);
		IReadOnlyList<PvfToken> main = Read("contents/2022/noblessecode/etc/noblessecode.etc");
		Recruiting = Position("recruiting area");
		Waiting = Position("waiting area");
		MinimumLevel = Number("enterance level");
		PrepareSeconds = Number("prepare start time");
		DisconnectSeconds = Number("keep room disconnect time");
		SuccessMovieSeconds = Number("success movie time");
		FailureMovieSeconds = Number("fail movie time");
		RewardSeconds = Number("reward time");
		MoveRecoveryRates = PvfSpecialFields.Integers(main, "town move recovery rate");
		Entrances = (from r in Rows(main, "enterance info", 3)
			select new Entrance(r[0], r[1], r[2])).ToDictionary((Entrance r) => r.Difficulty);
		IReadOnlyList<PvfToken> tokens = Block(main, "reward slot");
		MainRewardSlots = Slots(Block(tokens, "main"));
		CompanionRewardSlots = Slots(Block(tokens, "sub"));
		Nodes = PvfSpecialFields.Blocks(Block(main, "area info"), "area").Select(delegate(IReadOnlyList<PvfToken> b)
		{
			int num3 = PvfSpecialFields.Integer(b, "town map index");
			IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(b, "fixed formation");
			int count = readOnlyList.Count;
			if ((count != 0 && count != 2) || 1 == 0)
			{
				throw Bad("fixed formation");
			}
			return new Node(Int(b[0]), PvfSpecialFields.Integer(b, "phase"), num3, resolve("map", num3), (readOnlyList.Count == 0) ? ((Kind?)null) : new Kind?(ParseKind(Text(readOnlyList[0]))), (readOnlyList.Count == 0) ? (-1) : Int(readOnlyList[1]), PvfSpecialFields.Integers(b, "moveable area"), PvfSpecialFields.Integer(b, "map icon info appear") != 0);
		}).ToDictionary((Node a) => a.Id);
		Encounters = Rows(main, "passive object matched dungeon index", 4).Select(delegate(int[] r)
		{
			string path = resolve("dungeon", r[1]);
			IReadOnlyList<PvfToken> tokens2 = Read(path);
			int[] array = PvfSpecialFields.Integers(tokens2, "dungeon timeout");
			bool flag = PvfSpecialFields.Text(tokens2, "dungeon type") != ((r[2] == 1) ? "noblesse code boss" : "noblesse code") || array == null || array.Length != 2 || array[0] <= 0 || array[1] < 0;
			if (!flag)
			{
				int num3 = r[2];
				bool flag2 = ((num3 < 0 || num3 > 1) ? true : false);
				flag = flag2;
			}
			bool flag3 = flag;
			if (!flag3)
			{
				int num3 = r[3];
				bool flag2 = ((num3 < 0 || num3 > 1) ? true : false);
				flag3 = flag2;
			}
			if (flag3)
			{
				throw Bad("encounter dungeon");
			}
			return new Encounter(r[0], r[1], path, r[2] != 0, r[3] != 0, array[0], array[1]);
		}).ToDictionary((Encounter e) => e.Object);
		Events = (from b in PvfSpecialFields.Blocks(Block(main, "event info"), "event")
			select new Event(Int(b[0]), PvfSpecialFields.Text(b, "type"), PvfSpecialFields.Integers(b, "add info"), PvfSpecialFields.Integer(b, "passive object index"), PvfSpecialFields.OptionalInteger(b, "different event"), PvfSpecialFields.OptionalInteger(b, "different event probability").GetValueOrDefault())).ToDictionary((Event e) => e.Id);
		Formations = PvfSpecialFields.Blocks(Block(main, "area formation"), "formation").ToDictionary((IReadOnlyList<PvfToken> b) => Int(b[0]), delegate(IReadOnlyList<PvfToken> b)
		{
			if ((b.Count - 1) % 2 != 0)
			{
				throw Bad("formation extent");
			}
			return (from r in b.Skip(1).Chunk(2)
				select new Count(ParseKind(Text(r[0])), Int(r[1]))).ToArray();
		});
		Phases = PvfSpecialFields.Blocks(Block(main, "phase info"), "phase").Select(delegate(IReadOnlyList<PvfToken> b)
		{
			IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(b, "possible formation");
			Dictionary<Kind, int[]> dictionary = new Dictionary<Kind, int[]>();
			int num3;
			for (int i = 0; i < readOnlyList.Count; i += num3)
			{
				Kind key = ParseKind(Text(readOnlyList[i++]));
				if (i == readOnlyList.Count)
				{
					throw Bad("pool extent");
				}
				num3 = Int(readOnlyList[i++]);
				if (num3 <= 0 || num3 > readOnlyList.Count - i)
				{
					throw Bad("pool count");
				}
				dictionary.Add(key, readOnlyList.Skip(i).Take(num3).Select(Int)
					.ToArray());
			}
			return new Phase(Int(b[0]), (from r in Rows(b, "area formation probability", 2)
				select new Weighted(r[0], r[1])).ToArray(), dictionary);
		}).ToDictionary((Phase p) => p.Id);
		if (PvfSpecialFields.Integers(Read("worldmap/noblessecode.wdm"), "dungeon").Order().SequenceEqual(Encounters.Values.Select((Encounter e) => e.Dungeon).Order()) && Encounters.Values.Count((Encounter e) => e.Final) == 1 && MinimumLevel > 0 && Nodes.Count != 0 && Phases.Count != 0)
		{
			int[] moveRecoveryRates = MoveRecoveryRates;
			if (moveRecoveryRates != null && moveRecoveryRates.Length == 2 && moveRecoveryRates[0] >= 0 && moveRecoveryRates[1] >= 0 && Waiting.Town == Recruiting.Town && !Entrances.Values.Any(delegate(Entrance e)
			{
				int difficulty = e.Difficulty;
				bool flag = ((difficulty < 0 || difficulty > 255) ? true : false);
				return flag || e.Fatigue < 0 || e.Seconds <= 0;
			}) && Entrances.Keys.ToHashSet().SetEquals(MainRewardSlots.Keys) && Entrances.Keys.ToHashSet().SetEquals(CompanionRewardSlots.Keys))
			{
				foreach (Entrance value3 in Entrances.Values)
				{
					admission.Tickets("NOBLESSE CODE", value3.Difficulty);
				}
				foreach (Node value4 in Nodes.Values)
				{
					if (Phases.ContainsKey(value4.Phase) && value4.Destinations.Length != 0 && !value4.Destinations.Any((int id) => id < -1 || (id >= 0 && !pvfNoblesseCodeCatalog.Nodes.ContainsKey(id))))
					{
						Kind? fixedKind = value4.FixedKind;
						if (!fixedKind.HasValue)
						{
							continue;
						}
						Kind valueOrDefault = fixedKind.GetValueOrDefault();
						if (ValidValue(valueOrDefault, value4.FixedValue))
						{
							continue;
						}
					}
					throw Bad("node links");
				}
				foreach (Event value5 in Events.Values)
				{
					if (value5.AlternateChance >= 0)
					{
						int? alternate = value5.Alternate;
						if (alternate.HasValue)
						{
							int valueOrDefault2 = alternate.GetValueOrDefault();
							if (!Events.ContainsKey(valueOrDefault2))
							{
								goto IL_0663;
							}
						}
						if (value5.AlternateChance <= 0 || value5.Alternate.HasValue)
						{
							continue;
						}
					}
					goto IL_0663;
					IL_0663:
					throw Bad("event alternative");
				}
				foreach (Phase phase in Phases.Values)
				{
					ValidateWeights(phase.Formations);
					if (phase.Pools.Any<KeyValuePair<Kind, int[]>>((KeyValuePair<Kind, int[]> p) => p.Value.Distinct().Count() != p.Value.Length || p.Value.Any((int v) => !pvfNoblesseCodeCatalog.ValidValue(p.Key, v))))
					{
						throw Bad("pool links");
					}
					int num = Nodes.Values.Count((Node n) => n.Phase == phase.Id && !n.FixedKind.HasValue);
					Weighted[] formations = phase.Formations;
					foreach (Weighted weighted in formations)
					{
						if (!Formations.TryGetValue(weighted.Value, out Count[] value) || value.Select((Count c) => c.Kind).Distinct().Count() != value.Length || value.Any((Count c) => c.Quantity < 0 || !phase.Pools.TryGetValue(c.Kind, out int[] value2) || value2.Length < c.Quantity) || ((IEnumerable<Count>)value).Sum((Func<Count, long>)((Count c) => c.Quantity)) > num)
						{
							throw Bad("formation capacity");
						}
					}
				}
				Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(admission.Fingerprint + "\n" + string.Join("\n", sources.SelectMany<KeyValuePair<string, IReadOnlyList<PvfToken>>, string>((KeyValuePair<string, IReadOnlyList<PvfToken>> s) => new string[1] { s.Key }.Concat(s.Value.Select((PvfToken t) => $"{t.Kind}|{t.Bits}|{t.Text}"))))))).ToLowerInvariant();
				return;
			}
		}
		throw Bad("expedition identity");
		int Number(string tag)
		{
			int num3 = PvfSpecialFields.Integer(main, tag);
			if (num3 < 0)
			{
				throw Bad(tag);
			}
			return num3;
		}
		Place Position(string tag)
		{
			int[] array = PvfSpecialFields.Integers(main, tag);
			if (array == null || array.Length != 2 || array[0] <= 0 || array[1] < 0)
			{
				throw Bad(tag);
			}
			return new Place(array[0], array[1]);
		}
		IReadOnlyList<PvfToken> Read(string path)
		{
			if (!sources.TryGetValue(path, out IReadOnlyList<PvfToken> value2))
			{
				return sources[path] = read(path);
			}
			return value2;
		}
	}

	public bool ValidValue(Kind kind, int value)
	{
		switch (kind)
		{
		case Kind.None:
			return value == -1;
		case Kind.Event:
			return Events.ContainsKey(value);
		case Kind.Boss:
		case Kind.Named:
		case Kind.Normal:
		case Kind.Mission:
			return Encounters.ContainsKey(value);
		default:
			return false;
		}
	}

	public Formation[] CreateBoard(Random random)
	{
		List<Formation> list = (from n in Nodes.Values
			where n.FixedKind.HasValue
			select new Formation(n.Id, n.FixedKind.Value, n.FixedValue)).ToList();
		foreach (Phase phase in Phases.Values.OrderBy((Phase p) => p.Id))
		{
			int key = Choose(phase.Formations, random);
			int[] array = (from n in Nodes.Values
				where n.Phase == phase.Id && !n.FixedKind.HasValue
				select n.Id).Order().ToArray();
			random.Shuffle(array);
			int num = 0;
			Count[] array2 = Formations[key];
			foreach (Count count in array2)
			{
				int[] array3 = phase.Pools[count.Kind].ToArray();
				random.Shuffle(array3);
				for (int num3 = 0; num3 < count.Quantity; num3++)
				{
					list.Add(new Formation(array[num++], count.Kind, array3[num3]));
				}
			}
			while (num < array.Length)
			{
				list.Add(new Formation(array[num++], Kind.None, -1));
			}
		}
		return list.OrderBy((Formation r) => r.Area).ToArray();
	}

	public void ValidateInitialBoard(IReadOnlyList<Formation> board)
	{
		if (board.Count != Nodes.Count || board.Select((Formation r) => r.Area).Distinct().Count() != board.Count || !board.Select((Formation r) => r.Area).ToHashSet().SetEquals(Nodes.Keys) || board.Any((Formation r) => !ValidValue(r.Kind, r.Value)))
		{
			throw Bad("saved board identity");
		}
		foreach (Formation item in board)
		{
			Node node = Nodes[item.Area];
			if ((object)node == null)
			{
				continue;
			}
			Kind? fixedKind = node.FixedKind;
			if (fixedKind.HasValue)
			{
				Kind valueOrDefault = fixedKind.GetValueOrDefault();
				if (item.Kind != valueOrDefault || item.Value != node.FixedValue)
				{
					throw Bad("saved fixed node");
				}
			}
		}
		foreach (Phase phase in Phases.Values)
		{
			Formation[] cells = board.Where((Formation c) => Nodes[c.Area].Phase == phase.Id && !Nodes[c.Area].FixedKind.HasValue).ToArray();
			if (cells.Where((Formation c) => c.Kind != Kind.None).Any((Formation c) => !phase.Pools.TryGetValue(c.Kind, out int[] value) || !value.Contains(c.Value)) || (from c in cells
				where c.Kind != Kind.None
				group c by c.Kind).Any((IGrouping<Kind, Formation> g) => g.Select((Formation c) => c.Value).Distinct().Count() != g.Count()) || !phase.Formations.Where((Weighted f) => f.Weight > 0).Any(delegate(Weighted f)
			{
				Count[] counts = Formations[f.Value];
				return counts.All((Count c) => cells.Count((Formation r) => r.Kind == c.Kind) == c.Quantity) && cells.All((Formation c) => c.Kind == Kind.None || counts.Any((Count n) => n.Kind == c.Kind));
			}))
			{
				throw Bad("saved phase composition");
			}
		}
	}

	public int RewardSlots(int difficulty, bool owner, Random random)
	{
		if (!(owner ? MainRewardSlots : CompanionRewardSlots).TryGetValue(difficulty, out Weighted[] value))
		{
			throw Bad("reward difficulty");
		}
		return Choose(value, random);
	}

	private static int Choose(Weighted[] rows, Random random)
	{
		long num = random.NextInt64(((IEnumerable<Weighted>)rows).Sum((Func<Weighted, long>)((Weighted r) => r.Weight)));
		foreach (Weighted weighted in rows)
		{
			if ((num -= weighted.Weight) < 0)
			{
				return weighted.Value;
			}
		}
		throw Bad("weight selection");
	}

	private static Dictionary<int, Weighted[]> Slots(IReadOnlyList<PvfToken> tokens)
	{
		Dictionary<int, Weighted[]> dictionary = new Dictionary<int, Weighted[]>();
		int num = 0;
		while (num < tokens.Count)
		{
			if (tokens.Count - num < 2)
			{
				throw Bad("reward slot extent");
			}
			int key = Int(tokens[num++]);
			int num2 = Int(tokens[num++]);
			if (num2 <= 0 || num2 > (tokens.Count - num) / 2)
			{
				throw Bad("reward slot count");
			}
			Weighted[] array = (from r in tokens.Skip(num).Take(num2 * 2).Chunk(2)
				select new Weighted(Int(r[0]), Int(r[1]))).ToArray();
			num += num2 * 2;
			if (array.Any((Weighted r) => r.Value < 1))
			{
				throw Bad("reward slot value");
			}
			ValidateWeights(array);
			dictionary.Add(key, array);
		}
		return dictionary;
	}

	private static void ValidateWeights(Weighted[] rows)
	{
		if (rows.Length == 0 || rows.Any((Weighted r) => r.Weight < 0) || ((IEnumerable<Weighted>)rows).Sum((Func<Weighted, long>)((Weighted r) => r.Weight)) <= 0)
		{
			throw Bad("weights");
		}
	}

	private static IReadOnlyList<PvfToken> Block(IReadOnlyList<PvfToken> tokens, string name)
	{
		return PvfSpecialFields.Blocks(tokens, name).Single();
	}

	private static int[][] Rows(IReadOnlyList<PvfToken> tokens, string name, int width)
	{
		int[] array = PvfSpecialFields.Integers(tokens, name);
		if (array.Length == 0 || array.Length % width != 0)
		{
			throw Bad(name);
		}
		return array.Chunk(width).ToArray();
	}

	private static int Int(PvfToken t)
	{
		if (!t.IsInteger)
		{
			throw Bad("integer");
		}
		return t.Bits;
	}

	private static string Text(PvfToken t)
	{
		if (t.Kind != 3)
		{
			string text = t.Text;
			if (text != null && text.Length > 0)
			{
				return text;
			}
		}
		throw Bad("text");
	}

	private static Kind ParseKind(string value)
	{
		return value switch
		{
			"none" => Kind.None, 
			"boss dungeon" => Kind.Boss, 
			"named dungeon" => Kind.Named, 
			"normal dungeon" => Kind.Normal, 
			"event" => Kind.Event, 
			"mission" => Kind.Mission, 
			_ => throw Bad("formation kind " + value), 
		};
	}

	private static InvalidDataException Bad(string field)
	{
		return new InvalidDataException("Invalid CN Noblesse Code: " + field);
	}
}
