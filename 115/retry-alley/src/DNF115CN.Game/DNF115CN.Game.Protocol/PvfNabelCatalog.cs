using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfNabelCatalog
{
	public sealed record PlacingRule(string Op, int[] Operand, int? CompareGroup, int[] Locations);

	public sealed record HpLock(int Level, int Hp);

	public sealed record ObjectDefinition(string Id, int Type)
	{
		public int MaxLevel { get; init; }

		public int StartingLevel { get; init; }

		public int StaticHp { get; init; }

		public int[] KeepHpWhenOffBattle { get; init; } = Array.Empty<int>();

		public HpLock[] HpLocks { get; init; } = Array.Empty<HpLock>();

		public string? CreateLevelReference { get; init; }

		public PlacingRule[] OnCreate { get; init; } = Array.Empty<PlacingRule>();

		public PlacingRule[] OnMove { get; init; } = Array.Empty<PlacingRule>();

		public PlacingRule[] OnAttack { get; init; } = Array.Empty<PlacingRule>();

		public int[] AimRules { get; init; } = Array.Empty<int>();

		public int AimTk { get; init; }

		public int AimTv { get; init; }

		public int AttackTk { get; init; }

		public int[] AttackTv { get; init; } = Array.Empty<int>();

		public int? FirstAttackTv { get; init; }

		public int AttackingTk { get; init; }

		public int PlaceTk { get; init; }

		public int PlaceTv { get; init; }

		public int[] RegenTv { get; init; } = Array.Empty<int>();

		public int CreateTv { get; init; }

		public int RetryReserveTk { get; init; }

		public int HoldTk { get; init; }

		public int[] HoldTv { get; init; } = Array.Empty<int>();

		public HashSet<string> Flags { get; init; } = new HashSet<string>(StringComparer.Ordinal);

		public int BattleDungeon { get; init; }

		public int[] Monsters { get; init; } = Array.Empty<int>();

		public int[] Faces { get; init; } = Array.Empty<int>();

		public int[] Tooltips { get; init; } = Array.Empty<int>();

		public string[] Names { get; init; } = Array.Empty<string>();

		public string[] Penalties { get; init; } = Array.Empty<string>();

		public string[] Benefits { get; init; } = Array.Empty<string>();

		public string[] Roles { get; init; } = Array.Empty<string>();

		public int ClearDungeonAddPartyCoin { get; init; }

		public bool Is(string flag)
		{
			return Flags.Contains(flag);
		}

		public int Level(int requested)
		{
			return Math.Clamp(requested, 0, Math.Max(0, MaxLevel));
		}

		public int MonsterFor(int level)
		{
			if (Monsters.Length != 0)
			{
				return Monsters[Math.Clamp(level, 0, Monsters.Length - 1)];
			}
			return 0;
		}

		public static int ByLevel(int[] values, int level)
		{
			if (values.Length != 0)
			{
				if (level < 0 || level >= values.Length)
				{
					return values[^1];
				}
				return values[level];
			}
			return 0;
		}
	}

	public sealed record ObjectGroup(int Id, string? MemberStatus, string[] Members);

	public sealed record Marker(string Id, int MaxLevel, int DecayTime, int[] FixLocations);

	public sealed record ModeScript(string Mode, IReadOnlyDictionary<string, ObjectDefinition> Objects, IReadOnlyDictionary<int, ObjectGroup> Groups, IReadOnlyDictionary<string, Marker> Markers, int GraspingLevelUp, string Fingerprint);

	public sealed record NightmareMap(int Map, int Monster, int Count, int X, int Y);

	public sealed record Nightmare(int RaidMode, (int Hp, int Seconds)[] SubTimePerHp, NightmareMap[] Maps);

	public sealed record Buff(string Type, int Duration, int MaxStack, int? ChargeTk, int[] IntData);

	public sealed record Penalty(int[] NoMoveAndAttack, int[] NoWeapon, int MaxViolations);

	public const string Directory = "contents/2025/artificialgodraid/etc/";

	public static readonly string[] ModeNames = new string[4] { "normal", "hard", "single", "match" };

	public static readonly string[] BuffOrder = new string[6] { "ClearNightmare", "AddDamage", "Invincible", "Restore", "Interfere", "Teana" };

	public IReadOnlyDictionary<string, ModeScript> Modes { get; }

	public IReadOnlyDictionary<int, Nightmare> Nightmares { get; }

	public IReadOnlyDictionary<string, Buff> Buffs { get; }

	public Penalty IdlePenalty { get; }

	public string Fingerprint { get; }

	public static int TypeOf(string name)
	{
		return PvfRaidObjectTypes.TypeOf(name);
	}

	public static string ModeFromOptions(IReadOnlyList<byte> options)
	{
		if (options.Count >= 2)
		{
			if (options[1] == 0)
			{
				if (options[0] == 0)
				{
					return "normal";
				}
				return "single";
			}
			return "hard";
		}
		throw new InvalidDataException("Missing raid creation options");
	}

	public static byte ModeValue(string mode)
	{
		int num = Array.IndexOf(ModeNames, mode);
		if (num >= 0)
		{
			return (byte)num;
		}
		throw new InvalidDataException("Unknown Artificial God mode " + mode);
	}

	public PvfNabelCatalog(Func<string, IReadOnlyList<PvfToken>> read)
	{
		Dictionary<string, ModeScript> dictionary = new Dictionary<string, ModeScript>(StringComparer.Ordinal);
		List<PvfToken> list = new List<PvfToken>();
		string[] modeNames = ModeNames;
		foreach (string text in modeNames)
		{
			string arg = "contents/2025/artificialgodraid/etc/" + ((text == "normal") ? "nabelobject.cos" : ("nabelobject_" + text + ".cos"));
			IReadOnlyList<PvfToken> readOnlyList = read(arg);
			list.AddRange(readOnlyList);
			dictionary.Add(text, ParseMode(text, readOnlyList));
		}
		IReadOnlyList<PvfToken> readOnlyList2 = read("contents/2025/artificialgodraid/etc/nabelnightmare.cos");
		IReadOnlyList<PvfToken> readOnlyList3 = read("contents/2025/artificialgodraid/etc/artificialgodbuff.cos");
		IReadOnlyList<PvfToken> readOnlyList4 = read("contents/2025/artificialgodraid/etc/nabelpenalty.cos");
		list.AddRange(readOnlyList2);
		list.AddRange(readOnlyList3);
		list.AddRange(readOnlyList4);
		Modes = dictionary;
		Nightmares = PvfSpecialFields.Blocks(readOnlyList2, "nightmare info").Select(ParseNightmare).ToDictionary((Nightmare n) => n.RaidMode);
		Buffs = (from block in PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(readOnlyList3, "raid buff").Single(), "buff info")
			select new Buff(PvfSpecialFields.Text(block, "type"), PvfSpecialFields.Integer(block, "duration"), PvfSpecialFields.Integer(block, "max stack"), PvfSpecialFields.OptionalInteger(block, "charge tk"), Ints(PvfSpecialFields.Blocks(block, "int data").FirstOrDefault() ?? Array.Empty<PvfToken>()))).ToDictionary<Buff, string>((Buff b) => b.Type, StringComparer.Ordinal);
		IReadOnlyList<PvfToken> tokens = PvfSpecialFields.Blocks(readOnlyList4, "nabel penalty info").Single();
		IdlePenalty = new Penalty(PvfSpecialFields.Integers(tokens, "no move and attack check time"), PvfSpecialFields.Integers(tokens, "no equip weapon time"), PvfSpecialFields.Integer(tokens, "max violation count"));
		if (Nightmares.Count != 4 || BuffOrder.Any((string b) => !Buffs.ContainsKey(b)))
		{
			throw new InvalidDataException("Incomplete current CN Nabel nightmare or buff script");
		}
		string s = string.Join("\n", list.Select((PvfToken t) => $"{t.Kind}|{t.Bits}|{t.Text}"));
		Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
	}

	private static ModeScript ParseMode(string mode, IReadOnlyList<PvfToken> tokens)
	{
		IReadOnlyList<PvfToken> tokens2 = PvfSpecialFields.Blocks(tokens, "objects").Single();
		List<(ObjectDefinition, string)> list = new List<(ObjectDefinition, string)>();
		Dictionary<int, ObjectGroup> dictionary = new Dictionary<int, ObjectGroup>();
		foreach (var (text, readOnlyList) in TopLevelBlocks(tokens2))
		{
			if (text == "object")
			{
				list.Add(ParseObject(readOnlyList));
			}
			else if (text == "object group")
			{
				int id = PvfSpecialFields.Integer(readOnlyList, "id");
				IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Blocks(readOnlyList, "member status").FirstOrDefault();
				ObjectGroup objectGroup = new ObjectGroup(id, (readOnlyList2 != null) ? Texts(readOnlyList2).Single() : null, Texts(PvfSpecialFields.Blocks(readOnlyList, "member list").Single()));
				if (!dictionary.TryAdd(objectGroup.Id, objectGroup))
				{
					throw new InvalidDataException($"Duplicate Nabel object group {objectGroup.Id}");
				}
			}
		}
		Dictionary<string, ObjectDefinition> objects = new Dictionary<string, ObjectDefinition>(StringComparer.Ordinal);
		foreach (var item2 in list.Where<(ObjectDefinition, string)>(((ObjectDefinition Definition, string Source) p) => p.Source == null))
		{
			ObjectDefinition item = item2.Item1;
			if (!objects.TryAdd(item.Id, item))
			{
				throw new InvalidDataException("Duplicate Nabel object " + item.Id);
			}
		}
		foreach (var (objectDefinition, text2) in list.Where<(ObjectDefinition, string)>(((ObjectDefinition Definition, string Source) p) => p.Source != null))
		{
			if (!objects.TryGetValue(text2, out ObjectDefinition value))
			{
				throw new InvalidDataException("Missing Nabel copy source " + text2);
			}
			ObjectDefinition objectDefinition2 = value with
			{
				Id = objectDefinition.Id,
				Type = objectDefinition.Type
			};
			if (objectDefinition.AimTk != 0)
			{
				objectDefinition2 = objectDefinition2 with
				{
					AimTk = objectDefinition.AimTk
				};
			}
			if (objectDefinition.AttackTk != 0)
			{
				objectDefinition2 = objectDefinition2 with
				{
					AttackTk = objectDefinition.AttackTk
				};
			}
			if (objectDefinition.PlaceTk != 0)
			{
				objectDefinition2 = objectDefinition2 with
				{
					PlaceTk = objectDefinition.PlaceTk
				};
			}
			if (objectDefinition.HoldTk != 0)
			{
				objectDefinition2 = objectDefinition2 with
				{
					HoldTk = objectDefinition.HoldTk
				};
			}
			if (objectDefinition.RetryReserveTk != 0)
			{
				objectDefinition2 = objectDefinition2 with
				{
					RetryReserveTk = objectDefinition.RetryReserveTk
				};
			}
			if (!objects.TryAdd(objectDefinition2.Id, objectDefinition2))
			{
				throw new InvalidDataException("Duplicate Nabel object " + objectDefinition2.Id);
			}
		}
		Dictionary<string, Marker> dictionary2 = new Dictionary<string, Marker>(StringComparer.Ordinal);
		foreach (IReadOnlyList<PvfToken> item3 in PvfSpecialFields.Blocks(tokens, "markers").SelectMany((IReadOnlyList<PvfToken> m) => PvfSpecialFields.Blocks(m, "marker")))
		{
			Marker marker = new Marker(PvfSpecialFields.Text(item3, "id"), PvfSpecialFields.OptionalInteger(item3, "max level").GetValueOrDefault(), PvfSpecialFields.Integer(item3, "decay time"), PvfSpecialFields.Integers(item3, "fix location"));
			if (!dictionary2.TryAdd(marker.Id, marker))
			{
				throw new InvalidDataException("Duplicate Nabel marker " + marker.Id);
			}
		}
		foreach (ObjectGroup value2 in dictionary.Values)
		{
			if (value2.Members.Any((string m) => !objects.ContainsKey(m) && Array.IndexOf(PvfRaidObjectTypes.TypeNames, m) < 0))
			{
				throw new InvalidDataException($"Nabel group {value2.Id} names an unknown object");
			}
		}
		foreach (ObjectDefinition value3 in objects.Values)
		{
			foreach (PlacingRule item4 in value3.OnCreate.Concat(value3.OnMove).Concat(value3.OnAttack))
			{
				int? compareGroup = item4.CompareGroup;
				if (compareGroup.HasValue)
				{
					int valueOrDefault = compareGroup.GetValueOrDefault();
					if (!dictionary.ContainsKey(valueOrDefault))
					{
						throw new InvalidDataException($"Nabel object {value3.Id} compares missing group {valueOrDefault}");
					}
				}
			}
		}
		return new ModeScript(mode, objects, dictionary, dictionary2, PvfSpecialFields.OptionalInteger(tokens, "grasping traumat gen level up").GetValueOrDefault(), PvfModernRaidCatalog.Fingerprint(tokens));
	}

	private static (ObjectDefinition Definition, string? Source) ParseObject(IReadOnlyList<PvfToken> body)
	{
		string text = PvfSpecialFields.Text(body, "id");
		PvfSection[] sections = PvfTokens.Sections(TopLevel(body), quotedLabels: false).ToArray();
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Blocks(body, "hp lock").FirstOrDefault();
		int[] array = ((readOnlyList != null) ? PvfCatalogInts(readOnlyList) : Array.Empty<int>());
		if (array.Length % 2 != 0)
		{
			throw new InvalidDataException("Invalid Nabel hp lock for " + text);
		}
		string[] array2 = new string[11]
		{
			"is laser", "is bomb golem", "is siren head", "is nightmare object", "is mac", "is grasping traumat", "no random gen", "gen require field player", "unassign monster", "event monster position",
			"sync object hp"
		};
		ObjectDefinition obj = new ObjectDefinition(text, TypeOf(text))
		{
			MaxLevel = Int("max level"),
			StartingLevel = Int("starting level"),
			StaticHp = Int("static hp"),
			KeepHpWhenOffBattle = Ints("keep hp when off battle"),
			HpLocks = (from p in array.Chunk(2)
				select new HpLock(p[0], p[1])).ToArray(),
			CreateLevelReference = sections.FirstOrDefault((PvfSection s) => s.Name == "on create level ref")?.Values.Single().Text,
			OnCreate = Rules("on create location"),
			OnMove = Rules("on move location"),
			OnAttack = Rules("on attack location")
		};
		IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Blocks(body, "on aim").FirstOrDefault();
		obj = obj with { AimRules = ((readOnlyList2 != null) ? PvfSpecialFields.Integers(readOnlyList2, "aim rule") : Array.Empty<int>()) };
		obj = obj with { AimTk = Int("aim tk") };
		obj = obj with { AimTv = Int("aim tv") };
		obj = obj with { AttackTk = Int("attack tk") };
		obj = obj with { AttackTv = Ints("attack tv") };
		obj = obj with { FirstAttackTv = (sections.Any((PvfSection s) => s.Name == "first attack tv") ? new int?(Int("first attack tv")) : ((int?)null)) };
		obj = obj with { AttackingTk = Int("attacking tk") };
		obj = obj with { PlaceTk = Int("place tk") };
		obj = obj with { PlaceTv = Int("place tv") };
		obj = obj with { RegenTv = Ints("regen tv") };
		obj = obj with { CreateTv = Int("create tv") };
		obj = obj with { RetryReserveTk = Int("retry reserve tk") };
		obj = obj with { HoldTk = Int("hold tk") };
		obj = obj with { HoldTv = Ints("hold tv") };
		obj = obj with { Flags = sections.Select((PvfSection s) => s.Name).Where(((IEnumerable<string>)array2).Contains<string>).ToHashSet<string>(StringComparer.Ordinal) };
		obj = obj with { BattleDungeon = Int("battle dungeon") };
		obj = obj with { Monsters = IntList("monster index") };
		obj = obj with { Faces = IntList("monster face index") };
		obj = obj with { Tooltips = IntList("monster tooltip index") };
		obj = obj with { Names = List("monster name") };
		obj = obj with { Penalties = List("penalty tooltip") };
		obj = obj with { Benefits = List("benefit tooltip") };
		obj = obj with { Roles = List("role") };
		obj = obj with { ClearDungeonAddPartyCoin = Int("clear dungeon add party coin") };
		string item = sections.FirstOrDefault((PvfSection s) => s.Name == "copy src")?.Values.Single().Text;
		return (Definition: obj, Source: item);
		int Int(string name)
		{
			return sections.FirstOrDefault((PvfSection s) => s.Name == name)?.Integers.Single() ?? 0;
		}
		int[] IntList(string name)
		{
			IReadOnlyList<PvfToken> readOnlyList3 = PvfSpecialFields.Blocks(body, name).FirstOrDefault();
			if (readOnlyList3 == null)
			{
				return Array.Empty<int>();
			}
			return PvfCatalogInts(readOnlyList3);
		}
		int[] Ints(string name)
		{
			return sections.FirstOrDefault((PvfSection s) => s.Name == name)?.Integers ?? Array.Empty<int>();
		}
		string[] List(string name)
		{
			IReadOnlyList<PvfToken> readOnlyList3 = PvfSpecialFields.Blocks(body, name).FirstOrDefault();
			if (readOnlyList3 == null)
			{
				return Array.Empty<string>();
			}
			return Texts(readOnlyList3);
		}
		PlacingRule[] Rules(string name)
		{
			IReadOnlyList<PvfToken> readOnlyList3 = PvfSpecialFields.Blocks(body, name).FirstOrDefault();
			if (readOnlyList3 == null)
			{
				return Array.Empty<PlacingRule>();
			}
			return (from rule in PvfSpecialFields.Blocks(readOnlyList3, "placing rule")
				select new PlacingRule(PvfSpecialFields.Text(rule, "op"), PvfSpecialFields.Integers(rule, "operand"), PvfSpecialFields.OptionalInteger(rule, "compare group"), PvfSpecialFields.Integers(rule, "ldx"))).ToArray();
		}
	}

	private static Nightmare ParseNightmare(IReadOnlyList<PvfToken> body)
	{
		int[] array = PvfCatalogInts(PvfSpecialFields.Blocks(body, "sub time per hp").Single());
		if (array.Length % 2 != 0)
		{
			throw new InvalidDataException("Invalid Nabel nightmare HP table");
		}
		NightmareMap[] maps = PvfSpecialFields.Blocks(body, "map info").Select(delegate(IReadOnlyList<PvfToken> map)
		{
			IReadOnlyList<PvfToken> tokens = PvfSpecialFields.Blocks(map, "wave").Single();
			int[] array2 = PvfCatalogInts(PvfSpecialFields.Blocks(tokens, "monster").Single());
			int[] array3 = PvfSpecialFields.Integers(tokens, "spawn pos");
			if (array2.Length != 2 || array3.Length != 2)
			{
				throw new InvalidDataException("Invalid Nabel nightmare wave");
			}
			return new NightmareMap(PvfSpecialFields.Integer(map, "map index"), array2[0], array2[1], array3[0], array3[1]);
		}).ToArray();
		return new Nightmare(PvfSpecialFields.Integer(body, "raid mode"), (from p in array.Chunk(2)
			select (p[0], p[1])).ToArray(), maps);
	}

	private static IEnumerable<(string Name, IReadOnlyList<PvfToken> Body)> TopLevelBlocks(IReadOnlyList<PvfToken> tokens)
	{
		for (int i = 0; i < tokens.Count; i++)
		{
			if (tokens[i].Kind != 3)
			{
				continue;
			}
			string label = tokens[i].Label;
			if (label == null || label.StartsWith('/'))
			{
				continue;
			}
			int num = i + 1;
			int num2 = 1;
			int end = -1;
			for (int j = i + 1; j < tokens.Count; j++)
			{
				if (tokens[j].Kind == 3)
				{
					if (tokens[j].Label == label)
					{
						num2++;
					}
					else if (tokens[j].Label == "/" + label && --num2 == 0)
					{
						end = j;
						break;
					}
				}
			}
			if (end >= 0)
			{
				yield return (Name: label, Body: tokens.Skip(num).Take(end - num).ToArray());
				i = end;
			}
		}
	}

	private static IReadOnlyList<PvfToken> TopLevel(IReadOnlyList<PvfToken> body)
	{
		List<PvfToken> list = new List<PvfToken>();
		string text = null;
		int num = 0;
		foreach (PvfToken item in body)
		{
			if (item.Kind == 3)
			{
				string label = item.Label;
				if (label != null)
				{
					if (text == null && Closes(body, label))
					{
						text = label;
						num = 1;
						continue;
					}
					if (text != null)
					{
						if (label == text)
						{
							num++;
						}
						else if (label == "/" + text && --num == 0)
						{
							text = null;
						}
						continue;
					}
				}
			}
			if (text == null)
			{
				list.Add(item);
			}
		}
		return list;
	}

	private static bool Closes(IReadOnlyList<PvfToken> body, string label)
	{
		if (!label.StartsWith('/'))
		{
			return body.Any((PvfToken t) => t.Kind == 3 && t.Label == "/" + label);
		}
		return false;
	}

	private static string[] Texts(IReadOnlyList<PvfToken> tokens)
	{
		return (from t in tokens
			where t.Text != null && t.Kind != 3
			select t.Text).ToArray();
	}

	private static int[] PvfCatalogInts(IReadOnlyList<PvfToken> tokens)
	{
		return (from t in tokens
			where t.IsInteger
			select t.Bits).ToArray();
	}

	private static int[] Ints(IReadOnlyList<PvfToken> tokens)
	{
		return PvfCatalogInts(tokens);
	}
}
