using System;
using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfAsrahanLibraryCatalog
{
	public sealed record Pass(int Item, int Count, bool FatigueFree);

	public const string Path = "contents/2024/asrahanlibrary/etc/asrahanlibrary.cos";

	public const string DungeonPath = "contents/2024/asrahanlibrary/dungeon/100004006_asrahanlibrary.dgn";

	public const string PresentationPath = "contents/2024/asrahanlibrary/monster/boss/astronomical_object/action/proc.act";

	public int Dungeon { get; }

	public int Quest { get; }

	public int Level { get; }

	public int BasisLevel { get; }

	public int PartyLimit { get; }

	public int Difficulty { get; }

	public int Fame { get; }

	public int Map { get; }

	public int ClearActor { get; }

	public int HighestTrigger { get; }

	public int[] SpawnTriggers { get; }

	public uint[] ActorTemplates { get; }

	public int Fatigue { get; }

	public int MinimumFatigue { get; }

	public int StoneCost { get; }

	public int DefaultStone { get; }

	public int GuideGauge { get; }

	public int MaximumGauge { get; }

	public int BaseGauge { get; }

	public int EffectMilliseconds { get; }

	public int SafetyMaximum { get; }

	public int[] SafetyRange { get; }

	public int PrimevalGain => SafetyRange[0];

	public int MaximumStoredRecords => checked(2 * MaximumGauge - 1);

	public int MaximumStoredPrimeval => checked(SafetyMaximum + PrimevalGain - 1);

	public decimal[] GaugeFactors { get; }

	public int[] GaugeTickets { get; }

	public int[] Stones { get; }

	public Pass[] Passes { get; }

	public int[] UnavailableItems { get; }

	public int[] Worlds { get; }

	public FrozenDictionary<string, int> Discounts { get; }

	public FrozenDictionary<string, int> Presentation { get; }

	public string[] SourcePaths { get; }

	public string Fingerprint { get; }

	public PvfAsrahanLibraryCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve, IReadOnlyDictionary<int, string> dungeons, IReadOnlyDictionary<int, string> worlds, string pvfFingerprint)
	{
		PvfAsrahanLibraryCatalog pvfAsrahanLibraryCatalog = this;
		if (pvfFingerprint.Length != 64 || !pvfFingerprint.All(Uri.IsHexDigit))
		{
			throw Bad("PVF fingerprint");
		}
		Dictionary<string, IReadOnlyList<PvfToken>> sources = new Dictionary<string, IReadOnlyList<PvfToken>>(StringComparer.OrdinalIgnoreCase);
		Dungeon = dungeons.Single<KeyValuePair<int, string>>((KeyValuePair<int, string> p) => p.Value.Equals("contents/2024/asrahanlibrary/dungeon/100004006_asrahanlibrary.dgn", StringComparison.OrdinalIgnoreCase)).Key;
		IReadOnlyList<PvfToken> readOnlyList = Read("contents/2024/asrahanlibrary/dungeon/100004006_asrahanlibrary.dgn");
		IReadOnlyList<PvfToken> tokens = Read("contents/2024/asrahanlibrary/etc/asrahanlibrary.cos");
		if (PvfSpecialFields.Text(readOnlyList, "dungeon type") != "asrahan library")
		{
			throw Bad("dungeon type");
		}
		Quest = PvfSpecialFields.Integer(tokens, "asrahan library quest index");
		Read(resolve("quest", Quest));
		GuideGauge = PvfSpecialFields.Integer(tokens, "asrahan library guide line value");
		MaximumGauge = PvfSpecialFields.Integer(tokens, "asrahan library max value");
		BaseGauge = PvfSpecialFields.Integer(tokens, "asrahan library base rising value");
		EffectMilliseconds = PvfSpecialFields.Integer(tokens, "asrahan library effect time");
		SafetyMaximum = PvfSpecialFields.Integer(tokens, "safe drop max value");
		SafetyRange = PvfSpecialFields.Integers(tokens, "safe drop random rates");
		GaugeFactors = PvfSpecialFields.Field(tokens, "asrahan library random rates").Select(delegate(PvfToken t)
		{
			if (!t.IsInteger)
			{
				if (t.Kind != 2 || !float.IsFinite(t.Single))
				{
					throw Bad("gauge factor");
				}
				return (decimal)t.Single;
			}
			return t.Bits;
		}).ToArray();
		GaugeTickets = PvfSpecialFields.Integers(tokens, "asrahan library gauge ticket");
		HighestTrigger = PvfSpecialFields.Integer(tokens, "boss map highest monster trigger index");
		Level = PvfSpecialFields.Integer(readOnlyList, "minimum required level");
		BasisLevel = PvfSpecialFields.Integer(readOnlyList, "basis level");
		PartyLimit = PvfSpecialFields.Integer(readOnlyList, "limit party count");
		Difficulty = PvfSpecialFields.Integer(readOnlyList, "designate dungeon difficulty");
		Fatigue = PvfSpecialFields.Integer(readOnlyList, "use fatigue only start dungeon");
		MinimumFatigue = PvfSpecialFields.Integer(readOnlyList, "minimum enter fatigue");
		int[] array = PvfSpecialFields.Integers(readOnlyList, "hunt boss");
		IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Field(readOnlyList, "map specification");
		if (array.Length != 2 || array[0] <= 0 || array[1] != 1 || readOnlyList2.Count != 4 || readOnlyList2[0].Text != "boss" || readOnlyList2.Skip(1).Any((PvfToken t) => !t.IsInteger) || readOnlyList2[1].Bits != 0 || readOnlyList2[2].Bits != 0 || readOnlyList2[3].Bits <= 0)
		{
			throw Bad("single-room hunt");
		}
		Map = readOnlyList2[3].Bits;
		ClearActor = array[0];
		IReadOnlyList<PvfToken> readOnlyList3 = Read(resolve("map", Map));
		Read(resolve("monster", ClearActor));
		SpawnTriggers = PvfSpecialFields.Integers(readOnlyList3, "monster create trigger");
		if (SpawnTriggers.Length == 0 || SpawnTriggers.Any((int v) => v <= 0 || v > pvfAsrahanLibraryCatalog.HighestTrigger))
		{
			throw Bad("spawn triggers");
		}
		ActorTemplates = PvfAdventureBuilder.ActorsOf(readOnlyList3.ToArray(), BasisLevel, 1, story: true).Records.Select((byte[] r) => BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8))).ToArray();
		if (ActorTemplates.Length != SpawnTriggers.Length)
		{
			throw Bad("spawn slot count");
		}
		foreach (uint item in ActorTemplates.Distinct())
		{
			Read(resolve("monster", checked((int)item)));
		}
		if (PvfSpecialFields.Integer(readOnlyList, "reward card") != 0 || PvfSpecialFields.Integer(readOnlyList, "result board") != 0 || PvfSpecialFields.Integer(readOnlyList, "prohibit practice") != 1 || !readOnlyList.Any((PvfToken t) => t.Kind == 3 && t.Label == "disable clear reward") || !PvfSpecialFields.Integers(readOnlyList3, "dungeon").Contains(Dungeon))
		{
			throw Bad("clear/room policy");
		}
		IReadOnlyList<PvfToken> readOnlyList4 = PvfSpecialFields.Field(PvfSpecialFields.Blocks(Read("etc/dungeonetc/antievilinfo.etc"), "specific info").Single((IReadOnlyList<PvfToken> b) => PvfSpecialFields.OptionalInteger(b, "dungeon index") == pvfAsrahanLibraryCatalog.Dungeon), "difficult");
		bool flag = readOnlyList4.Count != 2;
		if (!flag)
		{
			string text = readOnlyList4[0].Text;
			flag = (!(text == "all") && !(text == "normal")) || 1 == 0;
		}
		if (flag || !readOnlyList4[1].IsInteger)
		{
			throw Bad("fame");
		}
		Fame = readOnlyList4[1].Bits;
		IReadOnlyList<PvfToken> tokens2 = PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(Read("etc/detectionstone.etc"), "asrahan library").Single(), "cost").Single();
		StoneCost = PvfSpecialFields.Integer(tokens2, "count");
		DefaultStone = PvfSpecialFields.Integer(tokens2, "default stone");
		Stones = PvfSpecialFields.Integers(tokens2, "stone list");
		IReadOnlyList<PvfToken> readOnlyList5 = PvfSpecialFields.Field(tokens2, "discount");
		Dictionary<string, int> dictionary = new Dictionary<string, int>();
		if (readOnlyList5.Count % 3 != 0)
		{
			throw Bad("discount rows");
		}
		for (int num = 0; num < readOnlyList5.Count; num += 3)
		{
			string text2 = readOnlyList5[num].Text;
			if (text2 == null || readOnlyList5[num + 1].Text != "-" || !readOnlyList5[num + 2].IsInteger || readOnlyList5[num + 2].Bits < 0)
			{
				throw Bad("discount");
			}
			dictionary.Add(text2, readOnlyList5[num + 2].Bits);
		}
		Discounts = dictionary.ToFrozenDictionary();
		IReadOnlyList<PvfToken> passes = Read("etc/freepassitem.etc");
		Passes = new(string, bool)[2]
		{
			("fatigue free asrahan library freepass item", true),
			("asrahan library freepass item", false)
		}.SelectMany(((string, bool) field) => Rows(PvfSpecialFields.Integers(passes, field.Item1), 3).Select(delegate(int[] r)
		{
			if (r[0] <= 0 || r[1] <= 0 || r[2] != 1)
			{
				throw Bad("pass");
			}
			return new Pass(r[0], r[1], field.Item2);
		})).ToArray();
		flag = Level <= 0 || BasisLevel <= 0;
		if (!flag)
		{
			int partyLimit = PartyLimit;
			flag = ((partyLimit < 1 || partyLimit > 4) ? true : false);
		}
		if (flag || Difficulty != 0 || Fame < 0 || HighestTrigger <= 0 || Fatigue <= 0 || MinimumFatigue <= 0 || MinimumFatigue > Fatigue || StoneCost <= 0 || Stones.Length == 0 || Stones.Any((int v) => v <= 0) || Stones.Distinct().Count() != Stones.Length || !Stones.Contains(DefaultStone) || Passes.Length == 0 || Passes.Select((Pass p) => p.Item).Distinct().Count() != Passes.Length || GuideGauge <= 0 || MaximumGauge < GuideGauge || BaseGauge <= 0 || EffectMilliseconds <= 0 || SafetyMaximum <= 0 || GaugeFactors.Length == 0 || GaugeFactors.Any((decimal v) => v <= 0m || v * (decimal)pvfAsrahanLibraryCatalog.BaseGauge > (decimal)pvfAsrahanLibraryCatalog.MaximumGauge) || SafetyRange.Length != 2 || SafetyRange[0] <= 0 || SafetyRange[1] < SafetyRange[0] || SafetyRange[1] > SafetyMaximum)
		{
			throw Bad("bounds");
		}
		List<int> list = new List<int>();
		foreach (int item2 in Stones.Concat(Passes.Select((Pass p) => p.Item)).Concat(GaugeTickets).Distinct())
		{
			string path;
			try
			{
				path = resolve("stackable", item2);
			}
			catch (KeyNotFoundException)
			{
				list.Add(item2);
				continue;
			}
			Read(path);
		}
		UnavailableItems = list.Order().ToArray();
		IReadOnlyList<PvfToken> readOnlyList6 = Read("contents/2024/asrahanlibrary/monster/boss/astronomical_object/action/proc.act");
		Dictionary<string, int> dictionary2 = new Dictionary<string, int>();
		for (int num2 = 0; num2 + 5 < readOnlyList6.Count; num2++)
		{
			if (readOnlyList6[num2].Label == "compare var" && readOnlyList6[num2 + 1].Text == "getHellDungeonItemRarity()" && readOnlyList6[num2 + 2].Label == "==" && int.TryParse(readOnlyList6[num2 + 3].Text, out var result) && readOnlyList6[num2 + 4].Label == "update var")
			{
				string text3 = readOnlyList6[num2 + 5].Text;
				if (text3 != null)
				{
					dictionary2.Add(text3, result);
				}
			}
		}
		if (dictionary2.Count != 4)
		{
			throw Bad("presentation");
		}
		Presentation = dictionary2.ToFrozenDictionary();
		Worlds = (from p in worlds
			where PvfSpecialFields.Blocks(read(p.Value), "dungeon").Any((IReadOnlyList<PvfToken> b) => b.Any((PvfToken t) => t.IsInteger && t.Bits == pvfAsrahanLibraryCatalog.Dungeon))
			select p.Key).Order().ToArray();
		if (Worlds.Length == 0)
		{
			throw Bad("world directory");
		}
		int[] worlds2 = Worlds;
		foreach (int key in worlds2)
		{
			Read(worlds[key]);
		}
		SourcePaths = sources.Keys.Order<string>(StringComparer.Ordinal).ToArray();
		Fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			pvfFingerprint = pvfFingerprint,
			scripts = SourcePaths.Select((string p) => new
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
		IReadOnlyList<PvfToken> Read(string text4)
		{
			if (!sources.TryGetValue(text4, out IReadOnlyList<PvfToken> value))
			{
				value = (sources[text4] = read(text4));
			}
			return value;
		}
	}

	private static int[][] Rows(int[] values, int width)
	{
		if (values.Length % width != 0)
		{
			throw Bad("integer rows");
		}
		return values.Chunk(width).ToArray();
	}

	private static InvalidDataException Bad(string value)
	{
		return new InvalidDataException("Invalid current Library " + value);
	}
}
