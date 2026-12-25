using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using DNF115CN.Game.Protocol;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class PvfRaidCatalog
{
	public sealed record FiendWarBossController(int Monster, int Side, int GroggyMilliseconds);

	private readonly Func<string, PvfToken[]> read;

	private readonly IReadOnlyDictionary<int, string> dungeons;

	private readonly IReadOnlyDictionary<int, string> maps;

	private readonly Func<int, bool> itemExists;

	private readonly Func<string, string>? readText;

	private readonly PvfToken[] script;

	private FiendWarBossController[]? fiendWarBossControllers;

	private int? fiendWarMerchantNpc;

	private int[]? ozmaBossMaps;

	private readonly Dictionary<int, (bool Boss, bool Dummy)> ozmaActors = new Dictionary<int, (bool, bool)>();

	private Dictionary<(int Dungeon, int Map), int>? ozmaSoloThresholds;

	private readonly ConcurrentDictionary<int, IReadOnlyDictionary<int, int[]>> ozmaMapGates = new ConcurrentDictionary<int, IReadOnlyDictionary<int, int[]>>();

	private IReadOnlyDictionary<int, string>? ozmaObjects;

	private readonly ConcurrentDictionary<(int Dungeon, int Map), (int X, int Y)> ozmaAutoDashExits = new ConcurrentDictionary<(int, int), (int, int)>();

	private const string OzmaClientPath = "contents/2021/ozma_raid/etc/clientozmascript.cos";

	private const string OzmaEngravingPath = "contents/2021/ozma_raid/etc/ozmadedicatedoptionscript.cos";

	private string? runtimeFingerprint;

	private readonly Dictionary<(int Dungeon, int Map), int> sirocoGroggyDelays = new Dictionary<(int, int), int>();

	public PvfRaidAuctionRules.Timing? AuctionTiming
	{
		get
		{
			PvfRaidKind kind = Kind;
			if ((uint)kind > 1u)
			{
				return null;
			}
			return PvfRaidAuctionRules.ParseTiming(script);
		}
	}

	public PvfRaidRewardsCatalog CommonRewards { get; }

	public int ClientRaidId { get; }

	public PvfRaidKind Kind { get; }

	public string ScriptPath => PathFor(Kind);

	public IReadOnlyDictionary<string, int> Symbols { get; }

	public RaidRules.Variant[] Variants { get; }

	public int FiendWarMerchantNpc
	{
		get
		{
			int valueOrDefault = fiendWarMerchantNpc.GetValueOrDefault();
			if (!fiendWarMerchantNpc.HasValue)
			{
				valueOrDefault = PvfTokens.List(read("list/npc.lst")).Single((KeyValuePair<int, string> p) => p.Value.EndsWith("chn_fiendwar_merchant_kr.npc", StringComparison.OrdinalIgnoreCase)).Key;
				fiendWarMerchantNpc = valueOrDefault;
				return valueOrDefault;
			}
			return valueOrDefault;
		}
	}

	public IReadOnlyList<FiendWarBossController> FiendWarBossControllers => fiendWarBossControllers ?? (fiendWarBossControllers = new string[2] { "black", "white" }.Select((string colour) =>
	{
		string value = "boss_cosmofiend_" + colour + "_control";
		int[] array = Rows(read($"passiveobject/actionobject/fiendwar_kr/monster/boss_cosmofiend/{value}/{value}.obj"), "int data", 3).Single();
		bool flag = array[0] <= 0;
		if (!flag)
		{
			int num = array[1];
			bool flag2 = ((num < 0 || num > 1) ? true : false);
			flag = flag2;
		}
		if (flag || array[2] <= 0)
		{
			throw new PvfFormatException("Invalid current Fiend War boss controller");
		}
		return new FiendWarBossController(array[0], array[1], array[2]);
	}).ToArray());

	public int OzmaBoss
	{
		get
		{
			if (!IsOzma)
			{
				return 0;
			}
			return PvfSpecialFields.Integer(PvfSpecialFields.Blocks(read("contents/2021/ozma_raid/etc/clientozmascript.cos"), "ozma boss script").Single(), "bossmonsterindex");
		}
	}

	public IReadOnlyList<int> OzmaBossMaps => ozmaBossMaps ?? (ozmaBossMaps = (IsOzma ? (from d in Variants.SelectMany((RaidRules.Variant v) => v.Phases).SelectMany((RaidRules.Phase p) => p.Dungeons)
		select d.Id).Distinct().SelectMany((int d) => OzmaDungeonMaps(read(dungeons[d]))).Distinct()
		.Where(OzmaBossMap)
		.Order()
		.ToArray() : Array.Empty<int>()));

	private Dictionary<(int Dungeon, int Map), int> OzmaSoloThresholds => ozmaSoloThresholds ?? (ozmaSoloThresholds = ReadOzmaSoloThresholds());

	public bool IsOzma => Kind == PvfRaidKind.Ozma;

	public bool IsPrey => Kind == PvfRaidKind.Prey;

	public bool IsFiendWar => Kind == PvfRaidKind.FiendWar;

	public int? DailyAccountEntryLimit
	{
		get
		{
			if (!IsFiendWar && !IsPrey)
			{
				return null;
			}
			return Integer("daily account enter limit");
		}
	}

	public int[][] SanityEngravings
	{
		get
		{
			if (!IsOzma)
			{
				return Array.Empty<int[]>();
			}
			return Rows(read("contents/2021/ozma_raid/etc/ozmadedicatedoptionscript.cos"), "increasesanityvaluerate", 2);
		}
	}

	public string RulesFingerprint => runtimeFingerprint ?? (runtimeFingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
	{
		Kind = Kind,
		ClientRaidId = ClientRaidId,
		Variants = Variants,
		Main = script.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text }),
		Dungeons = from id in (from d in Variants.SelectMany((RaidRules.Variant v) => v.Phases).SelectMany((RaidRules.Phase p) => p.Dungeons)
				select d.Id).Distinct().Order()
			select new
			{
				Id = id,
				Limit = DungeonInteger(id, "limit time"),
				Coins = DungeonInteger(id, "coin limit", int.MaxValue)
			},
		Ozma = (IsOzma ? (from t in read("contents/2021/ozma_raid/etc/clientozmascript.cos")
			select new { t.Kind, t.Bits, t.Text }).ToArray() : Enumerable.Empty<PvfToken>().Select(t => new { t.Kind, t.Bits, t.Text }).ToArray()),
		Engravings = SanityEngravings,
		OzmaBossMaps = OzmaBossMaps,
		OzmaSoloExits = from p in OzmaSoloThresholds
			orderby p.Key.Dungeon, p.Key.Map
			select new
			{
				Dungeon = p.Key.Dungeon,
				Map = p.Key.Map,
				Hp = p.Value
			}
	}, new JsonSerializerOptions
	{
		NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
	}))));

	public bool HasAuction(RaidRules.Mode mode, int chaos)
	{
		if (Kind != PvfRaidKind.Siroco)
		{
			if (IsOzma && mode == RaidRules.Mode.Normal)
			{
				if (chaos >= 1)
				{
					return chaos <= 3;
				}
				return false;
			}
			return false;
		}
		return mode == RaidRules.Mode.Hard;
	}

	public PvfRaidAuctionRules.Weight[] AuctionCounts(RaidRules.Mode mode, int chaos)
	{
		if (!HasAuction(mode, chaos))
		{
			return Array.Empty<PvfRaidAuctionRules.Weight>();
		}
		int selector = (IsOzma ? chaos : 0);
		int[] array = PvfSpecialFields.Integers(PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(script, "bidding reward count").Single(), "hard").Single((IReadOnlyList<PvfToken> b) => b.Count > 0 && b[0].IsInteger && b[0].Bits == selector), "rate list");
		if (array.Length == 0 || array.Length % 2 != 0)
		{
			throw new InvalidDataException("Invalid legacy auction counts");
		}
		PvfRaidAuctionRules.Weight[] array2 = (from r in array.Chunk(2)
			select new PvfRaidAuctionRules.Weight(r[0], r[1])).ToArray();
		if (array2.Any((PvfRaidAuctionRules.Weight w) =>
		{
			int count = w.Count;
			return ((count < 0 || count > 255) ? true : false) || w.Rate < 0;
		}) || ((IEnumerable<PvfRaidAuctionRules.Weight>)array2).Sum((Func<PvfRaidAuctionRules.Weight, long>)((PvfRaidAuctionRules.Weight w) => w.Rate)) <= 0)
		{
			throw new InvalidDataException("Invalid legacy auction count pool");
		}
		return array2;
	}

	public static string PathFor(PvfRaidKind kind)
	{
		return kind switch
		{
			PvfRaidKind.Siroco => "etc/raid/siroco/siroco.etc",
			PvfRaidKind.Ozma => "contents/2021/ozma_raid/etc/ozma.etc",
			PvfRaidKind.Prey => "etc/raid/prey/prey.etc",
			PvfRaidKind.FiendWar => "etc/raid/fiendwar_kr/fiendwar.etc",
			_ => throw new ArgumentOutOfRangeException("kind"),
		};
	}

	public int Integer(string tag)
	{
		IReadOnlyList<PvfToken> tokens = script;
		string name;
		if (IsFiendWar)
		{
			string text;
			if (tag == "raid member max")
			{
				text = "fiendwar member max";
			}
			else
			{
				text = ((!(tag == "raid start minimum member")) ? tag : "fiendwar start minimum member");
			}
			name = text;
		}
		else
		{
			name = tag;
		}
		return PvfSpecialFields.Integer(tokens, name);
	}

	public int[] Integers(string tag)
	{
		if ((!IsFiendWar && !IsPrey) || !(tag == "revival time"))
		{
			return PvfSpecialFields.Integers(script, tag);
		}
		return Enumerable.Repeat(Rows("die imprison time", 1).First()[0], Variants.First().Phases.Length).ToArray();
	}

	private static int Optional(IReadOnlyList<PvfToken> tokens, string tag, int absent = 0)
	{
		return PvfSpecialFields.OptionalInteger(tokens, tag) ?? absent;
	}

	public PvfRaidCatalog(PvfRaidKind kind, Func<string, PvfToken[]> read, IReadOnlyDictionary<int, string> dungeons, IReadOnlyDictionary<int, string> maps, Func<int, bool> itemExists, Func<string, string>? readText = null)
	{
		Kind = kind;
		this.read = read;
		this.dungeons = dungeons;
		this.maps = maps;
		this.itemExists = itemExists;
		this.readText = readText;
		script = read(ScriptPath);
		Symbols = PvfRaidProgram.Symbols(read(ScriptPath + ".symbol"));
		CommonRewards = new PvfRaidRewardsCatalog(read);
		ClientRaidId = CommonRewards.IdFor(kind);
		Variants = ((kind == PvfRaidKind.FiendWar) ? LoadFiendVariants() : LoadVariants());
		if (Variants.Length == 0)
		{
			throw new InvalidDataException($"No current raid variants: {kind}");
		}
	}

	private RaidRules.Variant[] LoadVariants()
	{
		List<RaidRules.Variant> list = new List<RaidRules.Variant>();
		(RaidRules.Mode, string, string, string)[] array = new (RaidRules.Mode, string, string, string)[4]
		{
			(RaidRules.Mode.Normal, "phase", "entry cost", "raid party max"),
			(RaidRules.Mode.Hard, "raid phase of hardmode", "hard entry cost", "hard raid party max"),
			(RaidRules.Mode.Guide, "single raid phase", "single entry cost", "raid party max"),
			(RaidRules.Mode.Squad, "single apc raid phase", "single entry cost", "raid party max")
		};
		for (int i = 0; i < array.Length; i++)
		{
			(RaidRules.Mode, string, string, string) tuple = array[i];
			RaidRules.Mode mode = tuple.Item1;
			string item = tuple.Item2;
			string item2 = tuple.Item3;
			string item3 = tuple.Item4;
			IReadOnlyList<PvfToken>[] blocks = (from b in PvfSpecialFields.Blocks(script, item)
				where Kind != PvfRaidKind.Prey || PvfSpecialFields.Field(b, "phase name").Count > 0
				select b).ToArray();
			if (blocks.Length == 0)
			{
				continue;
			}
			PvfModernRaidCatalog.EntryCost[] array2 = ReadCosts(item2);
			if (array2.Length == 0 && mode != RaidRules.Mode.Normal)
			{
				array2 = ReadCosts("entry cost");
			}
			RaidRules.Phase[] array3 = blocks.Select((IReadOnlyList<PvfToken> block, int index) =>
			{
				RaidRules.Dungeon[] array4 = PvfRaidProgram.Dungeons(block, dungeons.ContainsKey);
				RaidRules.Rule[] rules = PvfRaidProgram.Read(block);
				if (array4.Length == 0 || array4.Select((RaidRules.Dungeon d) => d.Id).Distinct().Count() != array4.Length)
				{
					throw new InvalidDataException("Missing or duplicate raid dungeon");
				}
				RaidRules.Phase phase = new RaidRules.Phase(index, array4, CommonRewards.Resolve(ClientRaidId, mode, index, blocks.Length, PvfRaidProgram.Rewards(block, 6)), rules, Optional(block, "minimal dungeon clear count"))
				{
					IsOzma = (Kind == PvfRaidKind.Ozma),
					IsPrey = (Kind == PvfRaidKind.Prey),
					Prey = ((Kind == PvfRaidKind.Prey) ? ReadPreyPhase(block, index, mode == RaidRules.Mode.Guide, array4) : null)
				};
				RaidRules.Phase phase2 = phase;
				RaidRules.Mode mode2 = mode;
				bool single = (uint)(mode2 - 2) <= 1u;
				phase2.Single = single;
				phase.BossForms = ((Kind == PvfRaidKind.Siroco && index == 1) ? ReadBossForms(array4) : Array.Empty<int>());
				phase.SharedBossDamage = array4.Where((RaidRules.Dungeon d) => DamageSymbol(d.Id) != null).ToDictionary((RaidRules.Dungeon d) => d.Id, (RaidRules.Dungeon d) => DamageSymbol(d.Id));
				IReadOnlyDictionary<int, string> ozmaPatternStarts;
				if (Kind != PvfRaidKind.Ozma)
				{
					IReadOnlyDictionary<int, string> readOnlyDictionary = new Dictionary<int, string>();
					ozmaPatternStarts = readOnlyDictionary;
				}
				else
				{
					ozmaPatternStarts = ReadOzmaPatternStarts(rules);
				}
				phase.OzmaPatternStarts = ozmaPatternStarts;
				RaidRules.Phase phase3 = phase;
				bool flag = Kind == PvfRaidKind.Siroco && index == 1;
				if (flag)
				{
					mode2 = mode;
					bool flag2 = (uint)mode2 <= 1u;
					flag = flag2;
				}
				phase3.ResonanceTypeSymbol = (flag ? ReadResonanceType(array4) : null);
				return phase;
			}).ToArray();
			if (array3.Length != Integer("phase max"))
			{
				throw new InvalidDataException($"Phase count mismatch {Kind}/{mode}");
			}
			int num = ((Kind != PvfRaidKind.Prey) ? Integer(item3) : ((mode == RaidRules.Mode.Guide) ? 1 : (Integer("raid member max") / 4)));
			if (num <= 0)
			{
				throw new InvalidDataException("Invalid raid capacity");
			}
			list.Add(new RaidRules.Variant(mode, num, array3)
			{
				EntryCosts = array2
			});
		}
		return list.ToArray();
	}

	private PvfModernRaidCatalog.EntryCost[] ReadCosts(string tag)
	{
		int[] array = PvfSpecialFields.Integers(script, tag);
		if (array.Length % 2 != 0 || array.Chunk(2).Any((int[] row) => row[0] <= 0 || row[1] <= 0 || !itemExists(row[0])))
		{
			throw new InvalidDataException($"Invalid {Kind} [{tag}]");
		}
		return (from row in array.Chunk(2)
			select new PvfModernRaidCatalog.EntryCost((uint)row[0], (uint)row[1])).ToArray();
	}

	public string? DamageSymbol(int dungeon)
	{
		PvfRaidKind kind = Kind;
		if ((uint)(kind - 2) <= 1u)
		{
			return null;
		}
		if (Kind == PvfRaidKind.Ozma)
		{
			string[] array = new string[3] { "phase", "single raid phase", "single apc raid phase" };
			foreach (string name in array)
			{
				foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(script, name).Skip(1))
				{
					int num = Array.IndexOf((from d in PvfSpecialFields.Blocks(item, "dungeon info")
						where PvfSpecialFields.Field(d, "type").FirstOrDefault()?.Text == "throne of the chaos"
						select PvfSpecialFields.Integer(d, "index")).ToArray(), dungeon);
					if (num >= 0)
					{
						return $"thronechaos{num + 1} damage";
					}
				}
			}
			return null;
		}
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Blocks(script, "boss hp share dungeon").Single();
		if (readOnlyList.Count % 2 != 0)
		{
			throw new InvalidDataException("Truncated shared boss HP mapping");
		}
		for (int num2 = 0; num2 < readOnlyList.Count; num2 += 2)
		{
			if (!readOnlyList[num2].IsInteger || readOnlyList[num2 + 1].Kind != 3)
			{
				throw new InvalidDataException("Invalid shared boss HP mapping");
			}
			if (readOnlyList[num2].Bits == dungeon)
			{
				return readOnlyList[num2 + 1].Label;
			}
		}
		return null;
	}

	private IReadOnlyDictionary<int, string> ReadOzmaPatternStarts(IEnumerable<RaidRules.Rule> rules)
	{
		Dictionary<int, string> dictionary = new Dictionary<int, string>();
		foreach (RaidRules.Rule rule in rules)
		{
			for (int i = 1; i < rule.Behavior.Length; i++)
			{
				if (!(rule.Behavior[i - 1].Name == "set") || !(rule.Behavior[i].Name == "ozma pattern"))
				{
					continue;
				}
				int[] integers = rule.Behavior[i].Integers;
				if (integers != null && integers.Length == 1)
				{
					int id = integers[0];
					string name = Symbols.FirstOrDefault((KeyValuePair<string, int> p) => p.Value == id).Key;
					if (name == null || !Enumerable.Range(1, rule.Trigger.Length - 1).Any((int j) => rule.Trigger[j - 1].Name == "on change symbol" && rule.Trigger[j].Name == name))
					{
						throw new InvalidDataException("Ozma pattern has no matching start symbol");
					}
					if (dictionary.TryGetValue(id, out var value) && value != name)
					{
						throw new InvalidDataException("Ambiguous Ozma pattern");
					}
					dictionary[id] = name;
				}
			}
		}
		return dictionary;
	}

	private RaidRules.PreyPhaseRules ReadPreyPhase(IReadOnlyList<PvfToken> block, int phase, bool guide, RaidRules.Dungeon[] definitions)
	{
		IReadOnlyList<PvfToken> tokens = PvfSpecialFields.Blocks(script, "slenikon").First();
		int[] array = PvfSpecialFields.Integers(tokens, "hp decrease");
		if (phase >= array.Length || array.Any((int r) => r <= 0))
		{
			throw new InvalidDataException("Invalid Prey ship HP clock");
		}
		IReadOnlyList<PvfToken>[] source = PvfSpecialFields.Blocks(block, "dungeon info").ToArray();
		Dictionary<int, int> dictionary = source.Where((IReadOnlyList<PvfToken> d) => PvfSpecialFields.Field(d, "type").FirstOrDefault()?.Text == "slenikon defence").ToDictionary((IReadOnlyList<PvfToken> d) => PvfSpecialFields.Integer(d, "index"), (IReadOnlyList<PvfToken> d) => PvfSpecialFields.Integer(d, "rate"));
		if (dictionary.Values.Any((int w) => w <= 0))
		{
			throw new InvalidDataException("Invalid Prey defence weights");
		}
		return new RaidRules.PreyPhaseRules(PvfSpecialFields.Integer(tokens, "max hp"), array[phase], PvfSpecialFields.Integer(tokens, guide ? "single defence fail" : "defence fail"), PvfSpecialFields.Integers(tokens, "armor level hp boundary"), source.Where((IReadOnlyList<PvfToken> d) => PvfSpecialFields.Field(d, "single type").Count > 0).ToDictionary((IReadOnlyList<PvfToken> d) => PvfSpecialFields.Integer(d, "index"), (IReadOnlyList<PvfToken> d) => PvfSpecialFields.Integer(d, "single type")), dictionary)
		{
			FinalRoute = new int[6] { 320, 318, 320, 319, 320, 317 },
			BoardDungeons = ReadPreyBoard(phase, definitions)
		};
	}

	private string ReadResonanceType(RaidRules.Dungeon[] instances)
	{
		string text = dungeons[instances.First((RaidRules.Dungeon d) => DamageSymbol(d.Id) != null).Id].Replace('\\', '/').ToLowerInvariant();
		int num = text.IndexOf("/phase2/", StringComparison.Ordinal);
		if (num < 0 || !text.StartsWith("dungeon/", StringComparison.Ordinal))
		{
			throw new InvalidDataException("Missing Siroco phase-two content root");
		}
		int length = "dungeon/".Length;
		string text2 = text.Substring(length, num - length);
		int[] ids = (from s in PvfTokens.Sections(read("passiveobject/" + text2 + "/system/phase2/action/coffin_change.act"), quotedLabels: false)
			where s.Name == "check raid symbol"
			select s).SelectMany((PvfSection s) => s.Integers).Distinct().ToArray();
		return Symbols.Single((KeyValuePair<string, int> p) => ids.Contains(p.Value) && p.Key.StartsWith("truecoffin", StringComparison.Ordinal) && p.Key.EndsWith(" type", StringComparison.Ordinal)).Key;
	}

	private int[] ReadBossForms(RaidRules.Dungeon[] instances)
	{
		IReadOnlyDictionary<int, string> readOnlyDictionary = PvfTokens.List(read("list/monster.lst"));
		HashSet<int> hashSet = new string[3] { "truecoffin1 type", "truecoffin2 type", "truecoffin3 type" }.Select((string k) => Symbols[k]).ToHashSet();
		SortedSet<int> sortedSet = new SortedSet<int>();
		foreach (RaidRules.Dungeon item2 in instances.Where((RaidRules.Dungeon d) => DamageSymbol(d.Id) != null))
		{
			PvfToken[] array = read(dungeons[item2.Id]);
			int level = PvfSpecialFields.Integer(array, "basis level");
			int[] array2 = (from p in array.Select((PvfToken t, int i) => (t: t, i: i))
				where p.t.Kind == 3 && p.t.Label == "maze info"
				select p.i).ToArray();
			if (array2.Length == 0 && array.Any((PvfToken t) => t.Kind == 3 && t.Label == "map specification"))
			{
				array2 = new int[1];
			}
			HashSet<int> hashSet2 = new HashSet<int>();
			for (int num = 0; num < array2.Length; num++)
			{
				PvfAdventureBuilder.Cell[] cells = PvfAdventureBuilder.MazeOf(array[array2[num]..((num + 1 < array2.Length) ? array2[num + 1] : array.Length)], quest: true).Cells;
				foreach (PvfAdventureBuilder.Cell cell in cells)
				{
					hashSet2.Add(cell.Map);
					hashSet2.UnionWith(cell.Layers);
				}
			}
			foreach (int item3 in hashSet2)
			{
				byte[][] records = PvfAdventureBuilder.ActorsOf(read(maps[item3]), level, 1, story: true).Records;
				for (int num2 = 0; num2 < records.Length; num2++)
				{
					int key = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(records[num2].AsSpan(8)));
					if (!readOnlyDictionary.TryGetValue(key, out var value))
					{
						continue;
					}
					string text = PvfSpecialFields.Field(read(value), "proc action").FirstOrDefault()?.Text;
					if (text == null)
					{
						continue;
					}
					PvfSection[] array3 = PvfTokens.Sections(read(value.Substring(0, value.LastIndexOf('/') + 1) + text), quotedLabels: false).ToArray();
					for (int num3 = 0; num3 + 1 < array3.Length; num3++)
					{
						if (!(array3[num3].Name == "check raid symbol"))
						{
							continue;
						}
						int[] integers = array3[num3].Integers;
						if (integers == null || integers.Length != 1)
						{
							continue;
						}
						int item = integers[0];
						if (!hashSet.Contains(item) || !(array3[num3 + 1].Name == "=="))
						{
							continue;
						}
						integers = array3[num3 + 1].Integers;
						if (integers != null && integers.Length == 1)
						{
							int num4 = integers[0];
							if (num4 >= 0)
							{
								sortedSet.Add(num4);
							}
						}
					}
				}
			}
		}
		if (sortedSet.Count <= 0)
		{
			throw new InvalidDataException("Missing Siroco boss forms in CN monster actions");
		}
		return sortedSet.ToArray();
	}

	public int[][] Rows(string tag, int width)
	{
		return Rows(script, tag, width);
	}

	private static int[][] Rows(IReadOnlyList<PvfToken> tokens, string tag, int width)
	{
		int[] array = PvfSpecialFields.Integers(tokens, tag);
		if (array.Length % width != 0)
		{
			throw new InvalidDataException("Truncated raid integer rows " + tag);
		}
		return array.Chunk(width).ToArray();
	}

	private RaidRules.Variant[] LoadFiendVariants()
	{
		return new bool[2] { false, true }.Select((bool guide) =>
		{
			FiendWarRules.Variant variant = LoadFiend(guide);
			return new RaidRules.Variant(guide ? RaidRules.Mode.Guide : RaidRules.Mode.Normal, variant.MemberMax, new RaidRules.Phase[1]
			{
				new RaidRules.Phase(0, (from a in variant.Areas
					where a.Dungeon > 0
					select new RaidRules.Dungeon(a.Dungeon, string.Join(",", a.Roles), "open", $"fiend dungeon {a.Dungeon} hp", 0, 1, 0, Rows("die imprison time", 1).First()[0])).ToArray(), variant.Rewards, variant.Rules, variant.RequiredClears)
				{
					FiendWar = variant,
					Single = guide
				}
			})
			{
				EntryCosts = variant.EntryCosts
			};
		}).ToArray();
	}

	private FiendWarRules.Variant LoadFiend(bool guide)
	{
		IReadOnlyList<PvfToken> tokens = PvfSpecialFields.Blocks(script, guide ? "single raid phase" : "phase").Single();
		int[] waiting = Rows(script, guide ? "single waiting room" : "waiting room", 2).Single();
		PvfModernRaidCatalog.EntryCost[] array = ReadCosts(guide ? "single entry cost" : "entry cost");
		if (guide && array.Length == 0)
		{
			array = ReadCosts("entry cost");
		}
		FiendWarRules.Area[] areas = PvfSpecialFields.Blocks(tokens, "area info").Select((IReadOnlyList<PvfToken> tokens2) =>
		{
			int num4 = Optional(tokens2, "area index");
			PvfSection[] array4 = PvfTokens.Sections(tokens2, quotedLabels: false).ToArray();
			int num5 = Array.FindIndex(array4, (PvfSection s) => s.Name == "init state");
			if (num5 >= 0 && num5 + 1 < array4.Length && array4[num5 + 1].Values.Count == 1)
			{
				string text = array4[num5 + 1].Values[0].Text;
				if (text != null && Symbols.ContainsKey(array4[num5 + 1].Name))
				{
					int num6 = Optional(tokens2, "dungeon index", -1);
					if (num6 > 0 && !dungeons.ContainsKey(num6))
					{
						throw new PvfFormatException($"Missing Fiend War dungeon {num6}.");
					}
					return new FiendWarRules.Area(num4, Optional(tokens2, "worldmap index", -1), num6, Optional(tokens2, "dungeon limit time"), Optional(tokens2, "member max"), array4[num5 + 1].Name, text, (from r in Rows(tokens2, "move available map", 1)
						select r[0]).ToArray(), (from s in array4
						where s.Name.EndsWith(" area", StringComparison.Ordinal)
						select s.Name).ToArray());
				}
			}
			throw new PvfFormatException($"Invalid Fiend War area state {num4}.");
		}).ToArray();
		if (areas.Length == 0 || areas.Select((FiendWarRules.Area a) => a.Id).Distinct().Count() != areas.Length || !areas.Any((FiendWarRules.Area a) => a.Id == waiting[1]) || areas.Any((FiendWarRules.Area a) => a.MemberMax < 1 || a.LimitSeconds < 0 || a.Neighbours.Any((int n) => !areas.Any((FiendWarRules.Area b) => b.Id == n))))
		{
			throw new PvfFormatException("Invalid Fiend War area graph.");
		}
		RaidRules.Reward[] array2 = (from s in PvfTokens.Sections(PvfSpecialFields.Blocks(tokens, "clear reward item").Single(), quotedLabels: false)
			where s.Name == "state reward"
			select s).Select((PvfSection s) =>
		{
			if (s.Values.Count != 5 || s.Values[0].Text == null || s.Values.Skip(1).Any((PvfToken t) => !t.IsInteger) || s.Values[2].Bits < 0)
			{
				throw new PvfFormatException("Invalid Fiend War reward row.");
			}
			return new RaidRules.Reward(s.Values[0].Text, s.Values[1].Bits, s.Values[2].Bits, s.Values[3].Bits, s.Values[4].Bits, 0);
		}).ToArray();
		PvfSection[] array3 = PvfTokens.Sections(tokens, quotedLabels: false).ToArray();
		List<RaidRules.Rule> list = new List<RaidRules.Rule>();
		for (int num = 0; num < array3.Length; num++)
		{
			if (!(array3[num].Name != "trigger"))
			{
				int num2 = ++num;
				for (; num < array3.Length && array3[num].Name != "/trigger"; num++)
				{
				}
				if (num + 1 >= array3.Length || array3[num + 1].Name != "behavior")
				{
					throw new PvfFormatException("Unpaired Fiend War trigger.");
				}
				PvfSection[] subArray = array3[num2..num];
				num2 = (num += 2);
				for (; num < array3.Length && array3[num].Name != "/behavior"; num++)
				{
				}
				if (num >= array3.Length)
				{
					throw new PvfFormatException("Unclosed Fiend War behavior.");
				}
				list.Add(new RaidRules.Rule(subArray, array3[num2..num]));
			}
		}
		int num3 = Integer(guide ? "single raid time over" : "phase time over");
		if (num3 <= 0 || array2.Length == 0 || list.Count == 0)
		{
			throw new PvfFormatException("Incomplete Fiend War variant.");
		}
		return new FiendWarRules.Variant(guide, waiting[0], waiting[1], guide ? 1 : Integer("fiendwar member max"), num3, Optional(tokens, "minimal dungeon clear count"), areas, array2, list.ToArray())
		{
			EntryCosts = array,
			EnemyWeights = Rows("enemy create rate", 2),
			MerchantWeights = Rows("merchant create rate", 3),
			MerchantPositions = Rows("merchant create pos", 3)
		};
	}

	public bool OzmaBossMap(int map)
	{
		return OzmaActor(map).Boss;
	}

	private static HashSet<int> OzmaDungeonMaps(PvfToken[] tokens)
	{
		int[] array = (from p in tokens.Select((PvfToken t, int i) => (t: t, i: i))
			where p.t.Kind == 3 && p.t.Label == "maze info"
			select p.i).ToArray();
		if (array.Length == 0)
		{
			array = new int[1];
		}
		HashSet<int> hashSet = new HashSet<int>();
		for (int num = 0; num < array.Length; num++)
		{
			PvfAdventureBuilder.Cell[] cells = PvfAdventureBuilder.MazeOf(tokens[array[num]..((num + 1 < array.Length) ? array[num + 1] : tokens.Length)], quest: true).Cells;
			foreach (PvfAdventureBuilder.Cell cell in cells)
			{
				hashSet.Add(cell.Map);
				hashSet.UnionWith(cell.Layers);
			}
		}
		return hashSet;
	}

	private (bool Boss, bool Dummy) OzmaActor(int map)
	{
		if (!IsOzma || !maps.TryGetValue(map, out string value))
		{
			return default;
		}
		if (ozmaActors.TryGetValue(map, out (bool, bool) value2))
		{
			return value2;
		}
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(read(value), "monster");
		bool flag = false;
		bool flag2 = false;
		int num = 0;
		while (num < readOnlyList.Count)
		{
			PvfToken[] array = readOnlyList.Skip(num).Take(8).ToArray();
			if (array.Length != 8 || array.Any((PvfToken t) => !t.IsInteger))
			{
				throw new InvalidDataException("Invalid Ozma map actor");
			}
			num += 8;
			bool flag3 = array[0].Bits == OzmaBoss;
			flag |= flag3;
			while (num < readOnlyList.Count && !readOnlyList[num].IsInteger)
			{
				string label = readOnlyList[num++].Label;
				flag2 |= flag3 && label == "dummy";
				if (label == "npc" && (num >= readOnlyList.Count || !readOnlyList[num++].IsInteger))
				{
					throw new InvalidDataException("Missing Ozma NPC index");
				}
			}
		}
		return ozmaActors[map] = (flag, flag2);
	}

	public int OzmaSoloExitHp(int dungeon, int map)
	{
		if (!IsOzma)
		{
			return 0;
		}
		return OzmaSoloThresholds.GetValueOrDefault((dungeon, map));
	}

	private Dictionary<(int Dungeon, int Map), int> ReadOzmaSoloThresholds()
	{
		Dictionary<(int, int), int> dictionary = new Dictionary<(int, int), int>();
		if (!IsOzma)
		{
			return dictionary;
		}
		foreach (int item in from d in (from d in Variants.Where((RaidRules.Variant v) =>
				{
					RaidRules.Mode mode = v.Mode;
					return (uint)(mode - 2) <= 1u;
				}).SelectMany((RaidRules.Variant v) => v.Phases).SelectMany((RaidRules.Phase p) => p.Dungeons)
				select d.Id).Distinct()
			where DamageSymbol(d) != null && dungeons[d].Contains("/ozma_guide/", StringComparison.OrdinalIgnoreCase)
			select d)
		{
			PvfToken[] tokens = read(dungeons[item]);
			IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(tokens, "create var");
			if (readOnlyList.Count % 2 != 0)
			{
				throw new InvalidDataException("Invalid Ozma dungeon variables");
			}
			HashSet<string> hashSet = (from p in readOnlyList.Chunk(2)
				where (p[1].IsInteger ? p[1].Bits : (int.TryParse(p[1].Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? result : (-1))) == Symbols["ozma pattern hp"]
				select p[0].Text).ToHashSet();
			foreach (int item2 in OzmaDungeonMaps(tokens))
			{
				(bool, bool) tuple = OzmaActor(item2);
				if (!tuple.Item1 || !tuple.Item2)
				{
					continue;
				}
				IReadOnlyDictionary<int, string> readOnlyDictionary = PvfTokens.List(read("list/passiveobject.lst"));
				HashSet<int> hashSet2 = new HashSet<int>();
				int[][] array = Rows(read(maps[item2]), "passive object", 4);
				foreach (int[] array2 in array)
				{
					if (!readOnlyDictionary.TryGetValue(array2[0], out var value))
					{
						continue;
					}
					string text = PvfSpecialFields.Field(read(value), "basic action").FirstOrDefault()?.Text;
					if (string.IsNullOrEmpty(text))
					{
						continue;
					}
					PvfToken[] tokens2 = read(value.Substring(0, value.LastIndexOf('/') + 1) + text);
					IReadOnlyList<PvfToken>[] array3 = PvfSpecialFields.Blocks(tokens2, "behavior").ToArray();
					foreach (IReadOnlyList<PvfToken> item3 in PvfSpecialFields.Blocks(tokens2, "trigger"))
					{
						IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Field(item3, "do behavior");
						if (readOnlyList2.Count != 2 || readOnlyList2[0].Text != "ME" || !readOnlyList2[1].IsInteger || readOnlyList2[1].Bits < 0 || readOnlyList2[1].Bits >= array3.Length || PvfSpecialFields.Field(array3[readOnlyList2[1].Bits], "set custom action").Count != 1)
						{
							continue;
						}
						IReadOnlyList<PvfSection> readOnlyList3 = PvfTokens.Sections(item3, quotedLabels: false);
						for (int num2 = 0; num2 + 1 < readOnlyList3.Count; num2++)
						{
							if (!(readOnlyList3[num2].Name == "check raid symbol") || readOnlyList3[num2].Values.Count != 1 || !hashSet.Contains(readOnlyList3[num2].Values[0].Text) || !(readOnlyList3[num2 + 1].Name == "<="))
							{
								continue;
							}
							int[] integers = readOnlyList3[num2 + 1].Integers;
							if (integers != null && integers.Length == 1)
							{
								int num3 = integers[0];
								if (num3 > 0 && num3 < 10000)
								{
									hashSet2.Add(num3);
								}
							}
						}
					}
				}
				if (hashSet2.Count != 1)
				{
					throw new InvalidDataException($"Ambiguous Ozma first-form exit HP: {item}/{item2}");
				}
				dictionary.Add((item, item2), hashSet2.Single());
			}
		}
		return dictionary;
	}

	public int[] OzmaInnerGrid(bool solo, bool special, byte slot)
	{
		if (!IsOzma || slot > 3)
		{
			throw new ArgumentOutOfRangeException("slot");
		}
		PvfRaidCatalog pvfRaidCatalog = this;
		string tag;
		if (solo)
		{
			tag = "single ego in chaos map grid";
		}
		else
		{
			tag = (special ? "special ego in chaos map grid" : "ego in chaos map grid");
		}
		return pvfRaidCatalog.Rows(tag, 4)[solo ? (special ? 1 : 0) : ((int)slot)];
	}

	public int[]? OzmaDirectMove(int map, int target)
	{
		if (!IsOzma || !maps.ContainsKey(map) || !dungeons.ContainsKey(target))
		{
			return null;
		}
		return ozmaMapGates.GetOrAdd(map, ReadOzmaGates).GetValueOrDefault(target)?.ToArray();
	}

	private IReadOnlyDictionary<int, int[]> ReadOzmaGates(int map)
	{
		string arg = maps[map];
		Dictionary<int, int[]> dictionary = new Dictionary<int, int[]>();
		IReadOnlyDictionary<int, string> readOnlyDictionary = ozmaObjects ?? (ozmaObjects = PvfTokens.List(read("list/passiveobject.lst")));
		int[][] array = Rows(read(arg), "passive object", 4);
		foreach (int[] array2 in array)
		{
			if (!readOnlyDictionary.TryGetValue(array2[0], out var value))
			{
				continue;
			}
			PvfToken[] tokens = read(value);
			if (PvfSpecialFields.Field(tokens, "passive object type").FirstOrDefault()?.Label != "warp object" || PvfSpecialFields.Field(tokens, "passive object sub type").Count != 0)
			{
				continue;
			}
			IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(tokens, "int data");
			if (readOnlyList.Count >= 16 && !readOnlyList.Any((PvfToken t) => !t.IsInteger))
			{
				int[] array3 = readOnlyList.Select((PvfToken t) => t.Bits).ToArray();
				if (array3[0] == 0 && array3[9] != 0 && dungeons.ContainsKey(array3[2]))
				{
					int key = array3[2];
					int num = array3[2];
					int num2 = array3[3];
					int[] subArray = array3[10..16];
					int num3 = 0;
					int[] array4 = new int[2 + subArray.Length];
					array4[num3] = num;
					num3++;
					array4[num3] = num2;
					num3++;
					ReadOnlySpan<int> readOnlySpan = new ReadOnlySpan<int>(subArray);
					readOnlySpan.CopyTo(new Span<int>(array4).Slice(num3, readOnlySpan.Length));
					num3 += readOnlySpan.Length;
					dictionary[key] = array4;
				}
			}
		}
		return dictionary;
	}

	public bool OzmaDirectMoveMatches(int map, BakalBattleCn115.Crossing request, int designatedDifficulty)
	{
		if (request.NativeMode == 0)
		{
			int[] array = OzmaDirectMove(map, request.Dungeon);
			if (array != null && (request.Difficulty == designatedDifficulty || request.Difficulty == array[1]))
			{
				return array[2..].SequenceEqual(new int[6] { request.X, request.Y, request.SpawnX, request.SpawnY, request.Width, request.Height });
			}
		}
		return false;
	}

	public bool OzmaAreaHasGate(int area, int target)
	{
		if (OzmaArea(area) && dungeons.TryGetValue(area, out string value))
		{
			return OzmaDungeonMaps(read(value)).Any((int map) => OzmaDirectMove(map, target) != null);
		}
		return false;
	}

	public bool OzmaAutoDashExit(int dungeon, int map, int x, int y)
	{
		if (IsOzma)
		{
			(int, int) orAdd = ozmaAutoDashExits.GetOrAdd((dungeon, map), ReadOzmaAutoDashExit);
			if (orAdd.Item1 == x)
			{
				return orAdd.Item2 == y;
			}
			return false;
		}
		return false;
	}

	private (int X, int Y) ReadOzmaAutoDashExit((int Dungeon, int Map) key)
	{
		RaidRules.Variant[] array = Variants.Where((RaidRules.Variant v) => v.Phases.Any((RaidRules.Phase p) => p.Dungeons.Any((RaidRules.Dungeon d) => d.Id == key.Dungeon))).ToArray();
		if (array.Length == 0 || !maps.TryGetValue(key.Map, out string value))
		{
			return (X: -1, Y: -1);
		}
		PvfToken[] dungeon = read(dungeons[key.Dungeon]);
		if (PvfSpecialFields.OptionalInteger(dungeon, "move map even enemy") != 1)
		{
			return (X: -1, Y: -1);
		}
		PvfToken[] tokens = read(value);
		string text = PvfSpecialFields.Field(tokens, "basic action").FirstOrDefault()?.Text;
		if (string.IsNullOrEmpty(text) || !PvfSpecialFields.Blocks(read(Relative(value, text)), "auto dash command").Any((IReadOnlyList<PvfToken> b) => PvfSpecialFields.OptionalInteger(b, "map index") == key.Map))
		{
			return (X: -1, Y: -1);
		}
		int[] starts = (from p in dungeon.Select((PvfToken t, int i) => (t: t, i: i))
			where p.t.Kind == 3 && p.t.Label == "maze info"
			select p.i).ToArray();
		if (starts.Length == 0)
		{
			starts = new int[1];
		}
		(int, int)[] array2 = (from m in starts.Select((int start, int i) => PvfAdventureBuilder.MazeOf(dungeon[start..((i + 1 < starts.Length) ? starts[i + 1] : dungeon.Length)], quest: true))
			where m.Cells.Any((PvfAdventureBuilder.Cell c) => c.Map == key.Map || c.Layers.Contains(key.Map))
			select m.Boss).Distinct().ToArray();
		if (array2 != null && array2.Length == 1)
		{
			(int, int) tuple = array2[0];
			IReadOnlyDictionary<int, string> readOnlyDictionary = PvfTokens.List(read("list/monster.lst"));
			IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(tokens, "monster");
			int num = 0;
			while (num < readOnlyList.Count)
			{
				PvfToken[] array3 = readOnlyList.Skip(num).Take(8).ToArray();
				if (array3.Length != 8 || array3.Any((PvfToken t) => !t.IsInteger))
				{
					throw new InvalidDataException("Invalid Ozma auto-dash actor");
				}
				num += 8;
				while (num < readOnlyList.Count && !readOnlyList[num].IsInteger)
				{
					if (readOnlyList[num++].Label == "npc" && (num >= readOnlyList.Count || !readOnlyList[num++].IsInteger))
					{
						throw new InvalidDataException("Missing Ozma auto-dash NPC index");
					}
				}
				if (!readOnlyDictionary.TryGetValue(array3[0].Bits, out var value2))
				{
					continue;
				}
				value2 = value2.ToLowerInvariant();
				foreach (PvfToken item in PvfSpecialFields.Field(read(value2), "etc action"))
				{
					if (string.IsNullOrEmpty(item.Text))
					{
						continue;
					}
					PvfToken[] tokens2 = read(Relative(value2, item.Text));
					if (!array.Any((RaidRules.Variant v) => v.Mode == RaidRules.Mode.Normal) && !PvfSpecialFields.Blocks(tokens2, "dungeon index").Any((IReadOnlyList<PvfToken> b) => b.Any((PvfToken t) => t.IsInteger && t.Bits == key.Dungeon)))
					{
						continue;
					}
					foreach (IReadOnlyList<PvfToken> item2 in from b in PvfSpecialFields.Blocks(tokens2, "behavior")
						where b.Any((PvfToken t) => t.Label == "auto dash command off")
						select b)
					{
						foreach (IReadOnlyList<PvfToken> item3 in PvfSpecialFields.Blocks(item2, "kick out map character"))
						{
							IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Field(item3, "move map grid");
							if (readOnlyList2 == null || readOnlyList2.Count != 2)
							{
								continue;
							}
							PvfToken pvfToken = readOnlyList2[0];
							if ((object)pvfToken == null || !pvfToken.IsInteger)
							{
								continue;
							}
							PvfToken pvfToken2 = readOnlyList2[1];
							if ((object)pvfToken2 != null && pvfToken2.IsInteger)
							{
								int bits = pvfToken.Bits;
								int bits2 = pvfToken2.Bits;
								(int, int) tuple2 = tuple;
								if (bits == tuple2.Item1 && bits2 == tuple2.Item2)
								{
									return tuple;
								}
							}
						}
					}
				}
			}
			return (X: -1, Y: -1);
		}
		return (X: -1, Y: -1);
		static string Relative(string owner, string action)
		{
			return owner.Substring(0, owner.LastIndexOf('/') + 1) + action.Replace('\\', '/').ToLowerInvariant();
		}
	}

	private IReadOnlyDictionary<int, int[]> ReadPreyBoard(int phase, RaidRules.Dungeon[] definitions)
	{
		if (readText == null)
		{
			throw new InvalidDataException("Prey requires current XUI board resources.");
		}
		XDocument xDocument = XDocument.Parse(readText($"{"ui/gcontents/190307_preyraid/"}navigation/mainphase{phase + 1}.xui").TrimEnd('\0'));
		Dictionary<int, int[]> result = new Dictionary<int, int[]>();
		foreach (XElement item in xDocument.Descendants("UIContainer"))
		{
			string text = ((string?)item.Attribute("ID")) ?? "";
			if (text.StartsWith("STR:xuiDgn", StringComparison.Ordinal))
			{
				if (!int.TryParse(text.AsSpan(10), out var result2) || result2 < 0 || result2 >= ((phase == 0) ? 16 : 4))
				{
					throw new PvfFormatException("Invalid Prey board slot.");
				}
				string text2 = (((string?)item.Attribute("UIPath")) ?? "").Replace('\\', '/').ToLowerInvariant();
				if (!text2.StartsWith("str:ui/gcontents/190307_preyraid/", StringComparison.Ordinal))
				{
					throw new PvfFormatException("Invalid Prey slot resource.");
				}
				XDocument xDocument2 = XDocument.Parse(readText(text2.Substring(4)).TrimEnd('\0'));
				HashSet<string> controls = (from e in xDocument2.Descendants().Single((XElement e) => (string?)e.Attribute("ID") == "STR:ctrlOn").Elements()
					select (string?)e.Attribute("ID")).ToHashSet(StringComparer.Ordinal);
				result.Add(((phase == 0) ? 301 : 317) + result2, (from d in definitions
					where controls.Contains("STR:" + Icon(d))
					select d.Id).ToArray());
			}
		}
		if (result.Count != ((phase == 0) ? 16 : 4) || definitions.Any((RaidRules.Dungeon d) => !result.Values.Any((int[] ids) => ids.Contains(d.Id))))
		{
			throw new PvfFormatException("Incomplete Prey board resources.");
		}
		return result;
		string Icon(RaidRules.Dungeon d)
		{
			switch (d.Type)
			{
			case "slenikon defence":
				return "aniIntercept";
			case "garden":
				return "aniGarden";
			case "sanctuary":
				return "aniHoly";
			case "magic tower":
				if (d.HpSymbol == $"{Integer("magic tower 1")} dgn hp")
				{
					return "aniNexus1";
				}
				if (d.HpSymbol == $"{Integer("magic tower 2")} dgn hp")
				{
					return "aniNexus2";
				}
				break;
			case "":
				if (d.HpSymbol == "4999 dgn hp")
				{
					return "aniTower";
				}
				if (d.HpSymbol == "5001 dgn hp")
				{
					return "aniBattleField";
				}
				break;
			case "big garden":
				return "aniGreatGarden";
			case "boss":
				return "aniIsys";
			}
			throw new PvfFormatException($"Unknown Prey board dungeon type: {d.Type}/{d.HpSymbol}.");
		}
	}

	public int WeeklyClearLimit(RaidRules.Mode mode)
	{
		if (mode != RaidRules.Mode.Hard)
		{
			return Integer("weekly clear count");
		}
		return Optional(script, "hard weekly clear count", Integer("weekly clear count"));
	}

	public RaidRules.Variant For(RaidRules.Mode mode)
	{
		return Variants.Single((RaidRules.Variant v) => v.Mode == mode);
	}

	public bool Supports(int dungeon)
	{
		return Variants.Any((RaidRules.Variant v) => v.Phases.Any((RaidRules.Phase p) => p.Dungeons.Any((RaidRules.Dungeon d) => d.Id == dungeon)));
	}

	public FiendWarRules.Variant FiendWarVariant(bool guide)
	{
		return For(guide ? RaidRules.Mode.Guide : RaidRules.Mode.Normal).Phases.Single().FiendWar ?? throw new InvalidOperationException("Not a Fiend War catalog.");
	}

	public int DungeonInteger(int dungeon, string tag, int absent = 0)
	{
		if (!Supports(dungeon))
		{
			return absent;
		}
		return Optional(read(dungeons[dungeon]), tag, absent);
	}

	public int OzmaAreaFor(int dungeon)
	{
		if (!IsOzma)
		{
			return 0;
		}
		int[]? array = Rows(read("contents/2021/ozma_raid/etc/clientozmascript.cos"), "ozma dungeon link", 2).SingleOrDefault((int[] r) => r[0] == dungeon);
		int num = ((array != null) ? array[1] : 0);
		if (num != 0)
		{
			return num;
		}
		return (from r in Rows(read("contents/2021/ozma_raid/etc/clientozmascript.cos"), "ozma area dungeon", 1)
			select r[0]).FirstOrDefault((int area) => OzmaAreaHasGate(area, dungeon));
	}

	public bool OzmaArea(int dungeon)
	{
		if (IsOzma)
		{
			return Rows(read("contents/2021/ozma_raid/etc/clientozmascript.cos"), "ozma area dungeon", 1).Any((int[] r) => r[0] == dungeon);
		}
		return false;
	}

	public bool SelectableDungeon(RaidRules.Mode mode, int dungeon)
	{
		if (For(mode).Phases.Any((RaidRules.Phase p) => p.Dungeons.Any((RaidRules.Dungeon d) => d.Id == dungeon)))
		{
			if (IsOzma && mode != RaidRules.Mode.Normal)
			{
				return dungeons[dungeon].Contains("/ozma_guide/", StringComparison.OrdinalIgnoreCase);
			}
			return true;
		}
		return false;
	}

	public int[] Sanity(string tag)
	{
		if (!IsOzma)
		{
			throw new InvalidOperationException("No sanity rules in this raid.");
		}
		return PvfSpecialFields.Integers(PvfSpecialFields.Blocks(script, "sanity gauge").Single(), tag);
	}

	public int SirocoSoloGroggyDelayMilliseconds(int dungeon, int map)
	{
		lock (sirocoGroggyDelays)
		{
			if (sirocoGroggyDelays.TryGetValue((dungeon, map), out var value))
			{
				return value;
			}
			if (Kind != PvfRaidKind.Siroco || DamageSymbol(dungeon) == null || !Variants.Where((RaidRules.Variant v) =>
			{
				RaidRules.Mode mode = v.Mode;
				return (uint)(mode - 2) <= 1u;
			}).Any((RaidRules.Variant v) => v.Phases.Any((RaidRules.Phase p) => p.Dungeons.Any((RaidRules.Dungeon d) => d.Id == dungeon))))
			{
				return 0;
			}
			IReadOnlyDictionary<int, string> readOnlyDictionary = PvfTokens.List(read("list/monster.lst"));
			byte[][] records = PvfAdventureBuilder.ActorsOf(read(maps[map]), 115, 1, story: true).Records;
			for (int num = 0; num < records.Length; num++)
			{
				int key = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(records[num].AsSpan(8)));
				if (!readOnlyDictionary.TryGetValue(key, out var value2))
				{
					continue;
				}
				string text = PvfSpecialFields.Field(read(value2), "proc action").FirstOrDefault()?.Text;
				if (text == null)
				{
					continue;
				}
				PvfToken[] tokens = read(value2.Substring(0, value2.LastIndexOf('/') + 1) + text);
				IReadOnlyList<PvfToken>[] array = PvfSpecialFields.Blocks(tokens, "behavior").ToArray();
				for (int num2 = 0; num2 < array.Length; num2++)
				{
					PvfSection[] sections = PvfTokens.Sections(array[num2], quotedLabels: false).ToArray();
					if (!Enumerable.Range(0, Math.Max(0, sections.Length - 1)).Any((int i) => sections[i].Name == "raid set symbol" && sections[i].Integers.SequenceEqual(new int[1] { Symbols["siroco groggy"] }) && sections[i + 1].Name == "=" && sections[i + 1].Integers.SequenceEqual(new int[1] { 1 })))
					{
						continue;
					}
					for (int num3 = 0; num3 < array.Length; num3++)
					{
						foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(array[num3], "target casting"))
						{
							if (PvfSpecialFields.OptionalInteger(item, "next behavior") != num2)
							{
								continue;
							}
							int num4 = PvfSpecialFields.Integer(item, "time");
							foreach (IReadOnlyList<PvfToken> item2 in PvfSpecialFields.Blocks(tokens, "trigger"))
							{
								IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(item2, "do behavior");
								if (PvfSpecialFields.OptionalInteger(item2, "limit") == 1 && readOnlyList.Count == 2 && !(readOnlyList[0].Text != "ME") && readOnlyList[1].IsInteger && readOnlyList[1].Bits == num3)
								{
									int num5 = PvfSpecialFields.Integer(item2, "check time");
									if (num5 > 0 && num4 > 0)
									{
										return sirocoGroggyDelays[(dungeon, map)] = checked(num5 + num4);
									}
								}
							}
						}
					}
				}
			}
			return sirocoGroggyDelays[(dungeon, map)] = 0;
		}
	}
}
