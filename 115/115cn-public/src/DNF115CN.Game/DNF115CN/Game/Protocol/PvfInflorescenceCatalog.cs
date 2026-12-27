using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfInflorescenceCatalog
{
	public enum NodeType
	{
		Start,
		Normal,
		Gimmick,
		Hidden,
		Boss
	}

	public sealed record Node(int Index, string Area, int Level, NodeType Type, int Map, int[] Links);

	public sealed record Boss(string Area, int Fake, int Monster);

	public sealed record Boxes(int Clear, int Bonus);

	public sealed record Award(int Item, int Count);

	public const string RulesPath = "contents/2025/infiniteinflorescence/etc/infiniteinflorescence.ctp";

	public const string DungeonPath = "contents/2025/infiniteinflorescence/dungeon/infiniteinflorescence.dgn";

	public const string ClearDummyPath = "contents/2025/infiniteinflorescence/monster/dummy/cleardummy.mob";

	public const string FinalDummyPath = "contents/2025/infiniteinflorescence/monster/dummy/finalcleardummy.mob";

	public const string StonePath = "etc/detectionstone.etc";

	public int Dungeon { get; }

	public int Level { get; }

	public int BasisLevel { get; }

	public int Fame { get; }

	public int Fatigue { get; }

	public int MinimumFatigue { get; }

	public int StoneCost { get; }

	public int DefaultStone { get; }

	public int[] Stones { get; }

	public int[] UnavailableItems { get; }

	public int StartMap { get; }

	public int StartNode { get; }

	public int ClearDummy { get; }

	public int FinalDummy { get; }

	public int TimeLimitMilliseconds { get; }

	public int MaxLevel { get; }

	public int RandomNode { get; }

	public int HiddenMinimumLevel { get; }

	public int HiddenMaximumLevel { get; }

	public FrozenDictionary<int, int> HiddenRates { get; }

	public int[] LinkRates { get; }

	public FrozenDictionary<int, Node> Nodes { get; }

	public FrozenDictionary<string, Boss> Bosses { get; }

	public FrozenDictionary<(string Area, NodeType Type), Boxes> Rewards { get; }

	public FrozenDictionary<int, int> Gates { get; }

	public FrozenDictionary<int, PvfBoosterTable.Group[]> Boosters { get; }

	public int[] Worlds { get; }

	public string Fingerprint { get; }

	public Node Start => Nodes[StartNode];

	public PvfInflorescenceCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, byte[]> raw, Func<string, int, string> resolve, IReadOnlyDictionary<int, string> dungeons, IReadOnlyDictionary<int, string> monsters, IReadOnlyDictionary<int, string> worlds, Func<int, PvfContentRecord?> stackable, Func<int, PvfContentRecord?> equipment, string pvfFingerprint)
	{
		PvfInflorescenceCatalog pvfInflorescenceCatalog = this;
		if (pvfFingerprint.Length != 64 || !pvfFingerprint.All(Uri.IsHexDigit))
		{
			throw Bad("PVF fingerprint");
		}
		Dictionary<string, IReadOnlyList<PvfToken>> sources = new Dictionary<string, IReadOnlyList<PvfToken>>(StringComparer.OrdinalIgnoreCase);
		byte[] array = raw("contents/2025/infiniteinflorescence/etc/infiniteinflorescence.ctp");
		PvfCtpTable table = new PvfCtpTable(array);
		Dungeon = dungeons.Single((KeyValuePair<int, string> p) => p.Value.Equals("contents/2025/infiniteinflorescence/dungeon/infiniteinflorescence.dgn", StringComparison.OrdinalIgnoreCase)).Key;
		if (Int("[representative dungeon index]") != Dungeon)
		{
			throw Bad("representative dungeon");
		}
		IReadOnlyList<PvfToken> readOnlyList = Read("contents/2025/infiniteinflorescence/dungeon/infiniteinflorescence.dgn");
		if (PvfSpecialFields.Text(readOnlyList, "dungeon type") != "infinite inflorescence" || !readOnlyList.Any((PvfToken t) => t.Kind == 3 && t.Label == "limit party") || PvfSpecialFields.Integer(readOnlyList, "reward card") != 0 || PvfSpecialFields.Integer(readOnlyList, "result board") != 0 || !readOnlyList.Any((PvfToken t) => t.Kind == 3 && t.Label == "disable clear reward"))
		{
			throw Bad("dungeon policy");
		}
		Level = PvfSpecialFields.Integer(readOnlyList, "minimum required level");
		BasisLevel = PvfSpecialFields.Integer(readOnlyList, "basis level");
		Fatigue = PvfSpecialFields.Integer(readOnlyList, "use fatigue only start dungeon");
		MinimumFatigue = PvfSpecialFields.Integer(readOnlyList, "minimum enter fatigue");
		IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Field(readOnlyList, "map specification");
		int[] array2 = PvfSpecialFields.Integers(readOnlyList, "size");
		if (array2 == null || array2.Length != 2 || array2[0] != 1 || array2[1] != 1 || readOnlyList2.Count != 4 || readOnlyList2[0].Text != "map" || readOnlyList2.Skip(1).Any((PvfToken t) => !t.IsInteger) || readOnlyList2[1].Bits != 0 || readOnlyList2[2].Bits != 0 || readOnlyList2[3].Bits <= 0)
		{
			throw Bad("single start map");
		}
		StartMap = readOnlyList2[3].Bits;
		Read(resolve("map", StartMap));
		Dictionary<int, Node> nodes = new Dictionary<int, Node>();
		foreach (PvfCtpTable.Value[] item2 in Values("[node base info]").Chunk(10))
		{
			if (item2.Length != 10)
			{
				throw Bad("node row width");
			}
			string text = Label(item2[3]);
			NodeType type = text switch
			{
				"normal" => (Number(item2[2]) != 0) ? NodeType.Normal : NodeType.Start, 
				"gimmick" => NodeType.Gimmick, 
				"hidden" => NodeType.Hidden, 
				"boss" => NodeType.Boss, 
				_ => throw Bad("node type " + text), 
			};
			Node node = new Node(Number(item2[0]), Label(item2[1]), Number(item2[2]), type, Number(item2[4]), (from l in item2[5..].Select(Number)
				where l != -1
				select l).ToArray());
			if (node.Index <= 0 || node.Index > 65535 || node.Map <= 0 || node.Level < 0 || !nodes.TryAdd(node.Index, node))
			{
				throw Bad("node " + node.Index);
			}
		}
		MaxLevel = Int("[max node level]");
		RandomNode = Int("[virtual node index for move random]");
		Node[] array3 = nodes.Values.Where((Node n) => n.Type == NodeType.Start).ToArray();
		Node start = default;
		int num;
		if (array3 != null && array3.Length == 1)
		{
			start = array3[0];
			if ((object)start != null && start.Area == "start")
			{
				num = ((start.Map != StartMap) ? 1 : 0);
				goto IL_052b;
			}
		}
		num = 1;
		goto IL_052b;
		IL_052b:
		bool flag = (byte)num != 0;
		int maxLevel;
		if (!flag)
		{
			maxLevel = MaxLevel;
			flag = ((maxLevel < 1 || maxLevel > 7) ? true : false);
		}
		bool flag2 = flag || nodes.ContainsKey(RandomNode);
		if (!flag2)
		{
			maxLevel = RandomNode;
			flag2 = ((maxLevel <= 0 || maxLevel > 65535) ? true : false);
		}
		if (flag2)
		{
			throw Bad("start node");
		}
		StartNode = start.Index;
		bool flag4;
		foreach (Node node2 in nodes.Values)
		{
			Read(resolve("map", node2.Map));
			NodeType type2 = node2.Type;
			flag2 = (uint)(type2 - 3) <= 1u;
			bool flag3 = flag2;
			flag2 = node2.Links.Length > 5 || flag3 != (node2.Links.Length == 0) || node2.Type == NodeType.Hidden != (node2.Level == 0 && node2.Type != NodeType.Start) || node2.Type == NodeType.Boss != (node2.Level == MaxLevel);
			if (!flag2)
			{
				type2 = node2.Type;
				flag = ((type2 == NodeType.Start || type2 == NodeType.Hidden) ? true : false);
				flag4 = !flag;
				if (flag4)
				{
					maxLevel = node2.Level;
					bool flag5 = ((maxLevel < 1 || maxLevel > 7) ? true : false);
					flag4 = flag5;
				}
				flag2 = flag4;
			}
			if (flag2 || node2.Links.Distinct().Count() != node2.Links.Length || node2.Links.Any((int l) =>
			{
				bool flag6 = l != pvfInflorescenceCatalog.RandomNode;
				if (flag6)
				{
					bool flag7 = !nodes.TryGetValue(l, out Node value);
					if (!flag7)
					{
						NodeType type3 = value.Type;
						bool flag8 = ((type3 == NodeType.Start || type3 == NodeType.Hidden) ? true : false);
						flag7 = flag8;
					}
					flag6 = flag7 || value.Level != node2.Level + 1;
				}
				return flag6;
			}) || (node2.Links.Length != 0 && (node2.Links[0] == RandomNode || (nodes[node2.Links[0]].Area != node2.Area && node2.Type != NodeType.Start))))
			{
				throw Bad("node links " + node2.Index);
			}
		}
		Nodes = nodes.ToFrozenDictionary();
		string[] array4 = (from n in nodes.Values
			where n.Type != NodeType.Start
			select n.Area).Distinct().ToArray();
		Dictionary<string, Boss> dictionary = new Dictionary<string, Boss>();
		foreach (PvfCtpTable.Value[] item3 in Values("[boss monster]").Chunk(3))
		{
			if (item3.Length != 3)
			{
				throw Bad("boss row");
			}
			Boss boss = new Boss(Label(item3[0]), Number(item3[1]), Number(item3[2]));
			if (!monsters.ContainsKey(boss.Fake) || !monsters.ContainsKey(boss.Monster) || !dictionary.TryAdd(boss.Area, boss))
			{
				throw Bad("boss " + boss.Area);
			}
		}
		if (!dictionary.Keys.Order().SequenceEqual(array4.Order()) || Enumerable.Count(nodes.Values, (Node n) => n.Type == NodeType.Boss) != dictionary.Count)
		{
			throw Bad("boss areas");
		}
		Bosses = dictionary.ToFrozenDictionary(StringComparer.Ordinal);
		ClearDummy = Int("[node clear dummy monster]");
		if (!monsters.ContainsKey(ClearDummy) || !Same(resolve("monster", ClearDummy), "contents/2025/infiniteinflorescence/monster/dummy/cleardummy.mob"))
		{
			throw Bad("node clear dummy");
		}
		int[] array5 = (from p in monsters
			where p.Value.Replace('\\', '/').EndsWith("contents/2025/infiniteinflorescence/monster/dummy/finalcleardummy.mob".Substring("contents/2025/".Length), StringComparison.OrdinalIgnoreCase)
			select p.Key into id
			where Same(resolve("monster", id), "contents/2025/infiniteinflorescence/monster/dummy/finalcleardummy.mob")
			select id).ToArray();
		List<string> list;
		PvfToken pvfToken2 = default;
		if (array5 != null && array5.Length == 1)
		{
			int num2 = array5[0];
			FinalDummy = num2;
			Read("contents/2025/infiniteinflorescence/monster/dummy/cleardummy.mob");
			Read("contents/2025/infiniteinflorescence/monster/dummy/finalcleardummy.mob");
			TimeLimitMilliseconds = Int("[dungeon time limit]");
			maxLevel = TimeLimitMilliseconds;
			if ((maxLevel < 60000 || maxLevel > 86400000) ? true : false)
			{
				throw Bad("time limit");
			}
			int[] array6 = Values("[link rate]").Select(Number).ToArray();
			if (array6.Length != MaxLevel * 2 || array6.Where((int _, int i) => i % 2 == 0).Select((int level, int i) => level != i).Any((bool b) => b) || array6.Where((int _, int i) => i % 2 == 1).Any((int r) => (r < 0 || r > 10000) ? true : false))
			{
				throw Bad("link rate");
			}
			LinkRates = array6.Where((int _, int i) => i % 2 == 1).ToArray();
			PvfCtpTable.Record parent = table.Single("[hidden node]");
			int[] array7 = table.Child(parent, "[level]").Values.Select(Number).ToArray();
			int[] array8 = table.Child(parent, "[rate]").Values.Select(Number).ToArray();
			if (array7 != null && array7.Length == 2)
			{
				int num3 = array7[0];
				int num4 = array7[1];
				if (num3 >= 1 && num4 >= num3 && num4 < MaxLevel && array8.Length % 2 == 0)
				{
					HiddenMinimumLevel = num3;
					HiddenMaximumLevel = num4;
					HiddenRates = array8.Chunk(2).ToFrozenDictionary((int[] r) =>
					{
						if (!nodes.TryGetValue(r[0], out Node value) || value.Type != NodeType.Hidden)
						{
							throw Bad("hidden rate node");
						}
						return r[0];
					}, (int[] r) =>
					{
						int num9 = r[1];
						if (num9 < 0 || num9 > 10000)
						{
							throw Bad("hidden rate");
						}
						return r[1];
					});
					Dictionary<(string, NodeType), Boxes> rewards = new Dictionary<(string, NodeType), Boxes>();
					HashSet<int> hashSet = new HashSet<int>();
					foreach (PvfCtpTable.Value[] item4 in Values("[random reward clear node]").Chunk(4))
					{
						if (item4.Length != 4)
						{
							throw Bad("reward row");
						}
						string text2 = Label(item4[1]);
						NodeType item = text2 switch
						{
							"normal" => NodeType.Normal, 
							"gimmick" => NodeType.Gimmick, 
							"hidden" => NodeType.Hidden, 
							"boss" => NodeType.Boss, 
							_ => throw Bad("reward type " + text2), 
						};
						Boxes boxes = new Boxes(Number(item4[2]), Number(item4[3]));
						if (!array4.Contains(Label(item4[0])) || boxes.Clear <= 0 || boxes.Bonus < 0 || !rewards.TryAdd((Label(item4[0]), item), boxes))
						{
							throw Bad("reward " + Label(item4[0]));
						}
						hashSet.Add(boxes.Clear);
						if (boxes.Bonus > 0)
						{
							hashSet.Add(boxes.Bonus);
						}
					}
					if (nodes.Values.Where((Node n) => n.Type != NodeType.Start).Any((Node n) => !rewards.ContainsKey((n.Area, n.Type))))
					{
						throw Bad("node without reward");
					}
					Rewards = rewards.ToFrozenDictionary();
					Dictionary<int, PvfBoosterTable.Group[]> dictionary2 = new Dictionary<int, PvfBoosterTable.Group[]>();
					list = new List<string>();
					foreach (int item5 in hashSet.Order())
					{
						PvfContentRecord pvfContentRecord = stackable(item5) ?? throw Bad("missing reward box " + item5);
						PvfBoosterTable.Group[] array9 = PvfBoosterTable.Read(pvfContentRecord, null, allowEmpty: true);
						foreach (uint item6 in (from c in array9.SelectMany((PvfBoosterTable.Group g) => g.Candidates)
							select c.Item into i
							where i != 0
							select i).Distinct())
						{
							if (checked((object)stackable((int)item6) == null && (object)equipment((int)item6) == null))
							{
								throw Bad("missing reward item " + item6);
							}
						}
						dictionary2[item5] = array9;
						list.Add(pvfContentRecord.Sha256);
					}
					Boosters = dictionary2.ToFrozenDictionary();
					Gates = Values("[select area]").Select(Number).Chunk(2).ToFrozenDictionary((int[] r) =>
					{
						if (r.Length != 2 || r[0] <= 0)
						{
							throw Bad("gate");
						}
						return r[0];
					}, (int[] r) =>
					{
						if (!start.Links.Contains(r[1]))
						{
							throw Bad("gate node");
						}
						return r[1];
					});
					if (Gates.Count != start.Links.Length)
					{
						throw Bad("start gates");
					}
					IReadOnlyList<PvfToken>[] array10 = (from b in PvfSpecialFields.Blocks(Read("etc/dungeonetc/antievilinfo.etc"), "specific info")
						where PvfSpecialFields.OptionalInteger(b, "dungeon index") == pvfInflorescenceCatalog.Dungeon
						select b).ToArray();
					IReadOnlyList<PvfToken> tokens = default;
					int num5;
					if (array10 != null && array10.Length == 1)
					{
						tokens = array10[0];
						num5 = 1;
					}
					else
					{
						num5 = 0;
					}
					flag2 = num5 == 0;
					if (!flag2)
					{
						IReadOnlyList<PvfToken> readOnlyList3 = PvfSpecialFields.Field(tokens, "difficult");
						if (readOnlyList3 != null && readOnlyList3.Count == 2)
						{
							PvfToken pvfToken = readOnlyList3[0];
							if ((object)pvfToken != null)
							{
								string text3 = pvfToken.Text;
								if (text3 == "all" || text3 == "normal")
								{
									pvfToken2 = readOnlyList3[1];
									if ((object)pvfToken2 != null && pvfToken2.IsInteger)
									{
										flag4 = true;
										goto IL_11cb;
									}
								}
							}
						}
						flag4 = false;
						goto IL_11cb;
					}
					goto IL_11d2;
				}
			}
			throw Bad("hidden node");
		}
		throw Bad("final clear dummy");
		IL_11cb:
		flag2 = !flag4;
		goto IL_11d2;
		IL_11d2:
		if (flag2)
		{
			throw Bad("fame");
		}
		Fame = pvfToken2.Bits;
		IReadOnlyList<PvfToken> tokens2 = PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(Read("etc/detectionstone.etc"), "infinite inflorescence").Single(), "cost").Single();
		StoneCost = PvfSpecialFields.Integer(tokens2, "count");
		DefaultStone = PvfSpecialFields.Integer(tokens2, "default stone");
		Stones = PvfSpecialFields.Integers(tokens2, "stone list");
		int[] array11 = PvfSpecialFields.Integers(readOnlyList, "required item");
		maxLevel = Level;
		flag4 = ((maxLevel < 1 || maxLevel > 255) ? true : false);
		if (!flag4)
		{
			int basisLevel = BasisLevel;
			flag4 = ((basisLevel < 1 || basisLevel > 255) ? true : false);
		}
		if (!flag4 && Fame >= 0 && Fatigue > 0 && MinimumFatigue > 0 && MinimumFatigue <= Fatigue && StoneCost > 0 && Stones.Length != 0 && !Stones.Any((int v) => v <= 0) && Stones.Distinct().Count() == Stones.Length && Stones.Contains(DefaultStone) && array11 != null && array11.Length >= 2)
		{
			int num6 = array11[0];
			int num7 = array11[1];
			if (num6 == DefaultStone && num7 == StoneCost)
			{
				List<int> list2 = new List<int>();
				array2 = Stones;
				foreach (int num8 in array2)
				{
					if ((object)stackable(num8) == null)
					{
						list2.Add(num8);
					}
				}
				if (list2.Contains(DefaultStone))
				{
					throw Bad("default stone");
				}
				UnavailableItems = list2.Order().ToArray();
				Worlds = (from p in worlds
					where PvfSpecialFields.Blocks(Read(p.Value), "dungeon").Any((IReadOnlyList<PvfToken> b) => b.Any((PvfToken t) => t.IsInteger && t.Bits == pvfInflorescenceCatalog.Dungeon))
					select p.Key).Order().ToArray();
				if (Worlds.Length == 0)
				{
					throw Bad("world registration");
				}
				string[] source = sources.Keys.Where((string p) => !worlds.Values.Contains(p, StringComparer.OrdinalIgnoreCase) || pvfInflorescenceCatalog.Worlds.Any((int w) => Same(worlds[w], p))).Order(StringComparer.Ordinal).ToArray();
				Fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
				{
					pvfFingerprint = pvfFingerprint,
					rules = Convert.ToHexString(SHA256.HashData(array)),
					boxes = list,
					final = FinalDummy,
					scripts = source.Select((string p) => new
					{
						path = p,
						tokens = sources[p].Select((PvfToken t) => new
						{
							Kind = t.Kind,
							Bits = ((t.Text == null) ? t.Bits : 0),
							Text = t.Text
						})
					})
				}))).ToLowerInvariant();
				return;
			}
		}
		throw Bad("admission bounds");
		int Int(string key)
		{
			PvfCtpTable.Value[] array12 = Values(key);
			if (array12 == null || array12.Length != 1)
			{
				throw Bad(key);
			}
			PvfCtpTable.Value v = array12[0];
			return Number(v);
		}
		static string Label(PvfCtpTable.Value v)
		{
			string text4 = v.Text;
			if (text4 == null || text4.Length <= 0)
			{
				throw Bad("label value " + v);
			}
			return text4;
		}
		static int Number(PvfCtpTable.Value v)
		{
			double? number = v.Number;
			if (number.HasValue)
			{
				double valueOrDefault = number.GetValueOrDefault();
				if (valueOrDefault == Math.Floor(valueOrDefault) && valueOrDefault >= -2147483648.0 && valueOrDefault <= 4294967295.0)
				{
					return (int)(long)valueOrDefault;
				}
			}
			throw Bad("integer value " + v);
		}
		IReadOnlyList<PvfToken> Read(string path)
		{
			if (!sources.TryGetValue(path, out IReadOnlyList<PvfToken> value))
			{
				value = (sources[path] = read(path));
			}
			return value;
		}
		PvfCtpTable.Value[] Values(string key)
		{
			return table.Single(key).Values;
		}
	}

	public int LinkRate(int level)
	{
		if (level < 0 || level >= LinkRates.Length)
		{
			return 0;
		}
		return LinkRates[level];
	}

	public Boxes BoxesOf(Node node)
	{
		return Rewards[(node.Area, node.Type)];
	}

	public Award[] Open(int box, Random random)
	{
		List<(int, int)> list = new List<(int, int)>();
		PvfBoosterTable.Group[] array = Boosters[box];
		foreach (PvfBoosterTable.Group obj in array)
		{
			for (int j = 0; j < obj.Draws; j++)
			{
				PvfBoosterTable.Candidate candidate = PvfBoosterTable.Pick(obj, random.Next(obj.Candidates.Sum((PvfBoosterTable.Candidate c) => c.Weight)));
				if (candidate.Item != 0)
				{
					list.Add(checked(((int)candidate.Item, (int)candidate.Quantity)));
				}
			}
		}
		return list.GroupBy(((int Item, int Count) r) => r.Item).Select((IGrouping<int, (int Item, int Count)> g) => new Award(g.Key, g.Sum(((int Item, int Count) r) => r.Count))).ToArray();
	}

	private static bool Same(string a, string b)
	{
		return string.Equals(a.Replace('\\', '/'), b.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
	}

	private static InvalidDataException Bad(string field)
	{
		return new InvalidDataException("Invalid current Infinite Inflorescence " + field);
	}
}
