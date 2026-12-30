using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfArbitratorCatalog
{
	public sealed record Pass(int Item, int Count, bool FatigueFree);

	public sealed record Wave(int Order, int Group, int Monster, int Role);

	public sealed record Route(int Maze, int StartMap, int BossMap, int SpecialObject, int X, int Y, int Z, Wave[] Waves);

	public const string Path = "contents/2023/arbitrator/etc/arbitrator.cos";

	public const string DungeonPath = "contents/2023/arbitrator/dungeon/arbitrator.dgn";

	public int Dungeon { get; }

	public int Quest { get; }

	public int Level { get; }

	public int BasisLevel { get; }

	public int PartyLimit { get; }

	public int StoneCost { get; }

	public int Fatigue { get; }

	public int MinimumFatigue { get; }

	public int ClearActor { get; }

	public int GuideGauge { get; }

	public int MaximumGauge { get; }

	public int BaseGauge { get; }

	public int SafetyMaximum { get; }

	public decimal[] GaugeFactors { get; }

	public int[] SafetyRange { get; }

	public int[] GaugeTickets { get; }

	public int[] Stones { get; }

	public Pass[] Passes { get; }

	public int[] UnavailableItems { get; }

	public int[] Worlds { get; }

	public int[] Difficulties { get; }

	public FrozenDictionary<int, int> Fame { get; }

	public FrozenDictionary<string, int> Discounts { get; }

	public Route[] Routes { get; }

	public FrozenDictionary<string, int> Presentation { get; }

	public string[] SourcePaths { get; }

	public string Fingerprint { get; }

	public PvfArbitratorCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve, IReadOnlyDictionary<int, string> dungeons, IReadOnlyDictionary<int, string> worlds, string pvfFingerprint)
	{
		PvfArbitratorCatalog pvfArbitratorCatalog = this;
		if (pvfFingerprint.Length != 64 || !pvfFingerprint.All(Uri.IsHexDigit))
		{
			throw Bad("PVF fingerprint");
		}
		Dictionary<string, IReadOnlyList<PvfToken>> sources = new Dictionary<string, IReadOnlyList<PvfToken>>(StringComparer.OrdinalIgnoreCase);
		Dungeon = dungeons.Single<KeyValuePair<int, string>>((KeyValuePair<int, string> p) => p.Value.Equals("contents/2023/arbitrator/dungeon/arbitrator.dgn", StringComparison.OrdinalIgnoreCase)).Key;
		IReadOnlyList<PvfToken> readOnlyList = Read("contents/2023/arbitrator/dungeon/arbitrator.dgn");
		IReadOnlyList<PvfToken> tokens = Read("contents/2023/arbitrator/etc/arbitrator.cos");
		Quest = PvfSpecialFields.Integer(tokens, "arbitrator quest index");
		Read(resolve("quest", Quest));
		GuideGauge = PvfSpecialFields.Integer(tokens, "arbitrator guide line value");
		MaximumGauge = PvfSpecialFields.Integer(tokens, "arbitrator max value");
		BaseGauge = PvfSpecialFields.Integer(tokens, "arbitrator base rising value");
		SafetyMaximum = PvfSpecialFields.Integer(tokens, "safe drop max value");
		GaugeFactors = PvfSpecialFields.Field(tokens, "arbitrator random rates").Select(delegate(PvfToken t)
		{
			if (!t.IsInteger)
			{
				if (t.Kind != 2)
				{
					throw Bad("gauge factors");
				}
				return (decimal)t.Single;
			}
			return t.Bits;
		}).ToArray();
		SafetyRange = PvfSpecialFields.Integers(tokens, "safe drop random rates");
		GaugeTickets = PvfSpecialFields.Integers(tokens, "arbitrator gauge ticket");
		if (GuideGauge <= 0 || MaximumGauge < GuideGauge || BaseGauge <= 0 || SafetyMaximum <= 0 || GaugeFactors.Length == 0 || GaugeFactors.Any((decimal v) => v <= 0m || v * (decimal)pvfArbitratorCatalog.BaseGauge > (decimal)pvfArbitratorCatalog.MaximumGauge) || SafetyRange.Length != 2 || SafetyRange[0] <= 0 || SafetyRange[1] < SafetyRange[0] || SafetyRange[1] > SafetyMaximum)
		{
			throw Bad("progress bounds");
		}
		Level = PvfSpecialFields.Integer(readOnlyList, "minimum required level");
		BasisLevel = PvfSpecialFields.Integer(readOnlyList, "basis level");
		PartyLimit = PvfSpecialFields.OptionalInteger(readOnlyList, "limit party count") ?? 4;
		int[] array = PvfSpecialFields.Integers(readOnlyList, "hell party required item count add");
		if (array.Length != 2 || array[0] != -5 || array[1] <= 0)
		{
			throw Bad("stone fee");
		}
		StoneCost = array[1];
		Fatigue = PvfSpecialFields.Integer(readOnlyList, "use fatigue only start dungeon");
		MinimumFatigue = PvfSpecialFields.Integer(readOnlyList, "minimum enter fatigue");
		int[] array2 = PvfSpecialFields.Integers(readOnlyList, "hunt boss");
		bool flag = array2.Length != 2 || array2[0] <= 0 || array2[1] != 1 || Level <= 0 || BasisLevel <= 0;
		if (!flag)
		{
			int partyLimit = PartyLimit;
			flag = ((partyLimit < 1 || partyLimit > 4) ? true : false);
		}
		if (flag || Fatigue <= 0 || MinimumFatigue <= 0 || MinimumFatigue > Fatigue)
		{
			throw Bad("dungeon bounds");
		}
		ClearActor = array2[0];
		if (PvfSpecialFields.Integer(readOnlyList, "reward card") != 0 || PvfSpecialFields.Integer(readOnlyList, "result board") != 0 || !readOnlyList.Any((PvfToken t) => t.Kind == 3 && t.Label == "disable clear reward"))
		{
			throw Bad("clear policy");
		}
		Difficulties = (from p in PvfSpecialFields.Integers(readOnlyList, "difficulty level").Select((int v, int i) => (v: v, i: i))
			where p.v != 0
			select p.i).ToArray();
		if (Difficulties.Length == 0 || Difficulties.Any((int d) => (d < 0 || d > 4) ? true : false))
		{
			throw Bad("difficulties");
		}
		IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(Read("etc/dungeonetc/antievilinfo.etc"), "specific info").Single((IReadOnlyList<PvfToken> b) => PvfSpecialFields.OptionalInteger(b, "dungeon index") == pvfArbitratorCatalog.Dungeon), "difficult").Single();
		string[] array3 = new string[5] { "normal", "expert", "master", "king", "slayer" };
		Dictionary<int, int> fameValues = new Dictionary<int, int>();
		int fallbackFame = 0;
		int num = 0;
		while (num < readOnlyList2.Count)
		{
			if (num + 1 < readOnlyList2.Count)
			{
				string text = readOnlyList2[num].Text;
				if (text != null && readOnlyList2[num + 1].IsInteger && readOnlyList2[num + 1].Bits >= 0)
				{
					if (text == "all")
					{
						fallbackFame = readOnlyList2[num + 1].Bits;
					}
					else
					{
						int num2 = Array.IndexOf(array3, text);
						if (num2 < 0)
						{
							throw Bad("fame key");
						}
						fameValues.Add(num2, readOnlyList2[num + 1].Bits);
					}
					num += 2;
					continue;
				}
			}
			throw Bad("fame");
		}
		Fame = Difficulties.ToFrozenDictionary((int d) => d, (int d) => fameValues.GetValueOrDefault(d, fallbackFame));
		IReadOnlyList<PvfToken> tokens2 = Read("etc/detectionstone.etc");
		Stones = PvfSpecialFields.Integers(tokens2, "arbitrator stone list").Append(PvfSpecialFields.Integer(tokens2, "default arbitrator stone index")).Distinct()
			.ToArray();
		IReadOnlyList<PvfToken> readOnlyList3 = PvfSpecialFields.Field(tokens2, "arbitrator enter discount");
		Dictionary<string, int> dictionary = new Dictionary<string, int>();
		if (readOnlyList3.Count % 3 != 0)
		{
			throw Bad("discounts");
		}
		for (int num3 = 0; num3 < readOnlyList3.Count; num3 += 3)
		{
			string text2 = readOnlyList3[num3].Text;
			if (text2 == null || readOnlyList3[num3 + 1].Text != "-" || !readOnlyList3[num3 + 2].IsInteger || readOnlyList3[num3 + 2].Bits < 0)
			{
				throw Bad("discount");
			}
			dictionary.Add(text2, readOnlyList3[num3 + 2].Bits);
		}
		Discounts = dictionary.ToFrozenDictionary();
		IReadOnlyList<PvfToken> passes = Read("etc/freepassitem.etc");
		Passes = new(string, bool)[3]
		{
			("fatigue free bonus gauge arbitrator freepass item", true),
			("fatigue free arbitrator freepass item", true),
			("arbitrator freepass item", false)
		}.SelectMany(((string, bool) k) => Rows(PvfSpecialFields.Field(passes, k.Item1), 3).Select(delegate(int[] r)
		{
			if (r[0] <= 0 || r[1] <= 0 || r[2] != 1)
			{
				throw Bad("freepass");
			}
			return new Pass(r[0], r[1], k.Item2);
		})).DistinctBy((Pass p) => p.Item).ToArray();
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
		Dictionary<int, (int Monster, int Role)> groups = new Dictionary<int, (int, int)>();
		int key = 0;
		foreach (PvfSection item3 in PvfTokens.Sections(Read("etc/hellparty.etc"), quotedLabels: false))
		{
			if (item3.Name == "group index")
			{
				key = item3.Integers.Single();
			}
			if (item3.Name == "group")
			{
				IReadOnlyList<PvfToken> values = item3.Values;
				if (values != null && values.Count == 3 && values[0].Text == "A" && values[1].IsInteger && values[2].IsInteger)
				{
					groups[key] = (values[1].Bits, values[2].Bits);
				}
			}
		}
		List<Route> list2 = new List<Route>();
		foreach (PvfSection item4 in from s in PvfTokens.Sections(readOnlyList, quotedLabels: false)
			where s.Name == "map specification"
			select s)
		{
			IReadOnlyList<PvfToken> values2 = item4.Values;
			if (values2.Count != 8 || values2[0].Text != "map" || values2[4].Text != "boss")
			{
				throw Bad("map graph");
			}
			int bits = values2[3].Bits;
			int bits2 = values2[7].Bits;
			Read(resolve("map", bits));
			IReadOnlyList<PvfToken> readOnlyList4 = PvfSpecialFields.Field(Read(resolve("map", bits2)), "special passive object");
			int num4 = readOnlyList4.ToList().FindIndex((PvfToken t) => t.Label == "hellparty");
			if (num4 == 5 && !readOnlyList4.Take(5).Any((PvfToken t) => !t.IsInteger))
			{
				if (!(readOnlyList4[readOnlyList4.Count - 1].Label != "/hellparty"))
				{
					Wave[] array4 = (from w in Rows(readOnlyList4.Skip(num4 + 1).Take(readOnlyList4.Count - num4 - 2).ToArray(), 3).Select(delegate(int[] row)
						{
							(int, int) value = default((int, int));
							bool flag2 = row[1] != 100 || row[2] <= 0 || !groups.TryGetValue(row[0], out value);
							if (!flag2)
							{
								int item = value.Item2;
								bool flag3 = ((item == 0 || item == 3) ? true : false);
								flag2 = !flag3;
							}
							if (flag2)
							{
								throw Bad("wave group");
							}
							Read(resolve("monster", value.Item1));
							return new Wave(row[2], row[0], value.Item1, value.Item2);
						})
						orderby w.Order
						select w).ToArray();
					if (array4.Length == 0 || array4.Select((Wave w) => w.Order).Distinct().Count() != array4.Length || array4[^1].Monster != ClearActor)
					{
						throw Bad("clear wave");
					}
					list2.Add(new Route(list2.Count, bits, bits2, readOnlyList4[0].Bits, readOnlyList4[1].Bits, readOnlyList4[2].Bits, readOnlyList4[3].Bits, array4));
					continue;
				}
			}
			throw Bad("special hell object");
		}
		Routes = list2.ToArray();
		if (Routes.Length == 0)
		{
			throw Bad("routes");
		}
		IReadOnlyList<PvfToken> readOnlyList5 = Read("contents/2023/arbitrator/dungeon/map/action/random.act");
		Dictionary<int, int> dictionary2 = new Dictionary<int, int>();
		IReadOnlyList<PvfToken>[] blocks = PvfSpecialFields.Blocks(readOnlyList5, "behavior").ToArray();
		for (int num5 = 0; num5 < readOnlyList5.Count - 7; num5++)
		{
			if (readOnlyList5[num5].Label == "compare var" && readOnlyList5[num5 + 1].Text == "getHellDungeonItemRarity()" && readOnlyList5[num5 + 2].Label == "==" && int.TryParse(readOnlyList5[num5 + 3].Text, out var result) && readOnlyList5[num5 + 4].Label == "do behavior" && readOnlyList5[num5 + 5].Text == "ME" && readOnlyList5[num5 + 6].IsInteger)
			{
				dictionary2.Add(readOnlyList5[num5 + 6].Bits, result);
			}
		}
		Presentation = dictionary2.ToFrozenDictionary((KeyValuePair<int, int> p) => PvfTokens.Sections(blocks[p.Key], quotedLabels: false).Single((PvfSection s) => s.Name == "dungeon symbol set" && s.Values.Count == 2 && s.Values[1].Bits == 1).Values[0].Text, (KeyValuePair<int, int> p) => p.Value);
		if (Presentation.Count != 4)
		{
			throw Bad("presentation");
		}
		Worlds = (from p in worlds
			where PvfSpecialFields.Blocks(read(p.Value), "dungeon").Any((IReadOnlyList<PvfToken> b) => b.Any((PvfToken t) => t.IsInteger && t.Bits == pvfArbitratorCatalog.Dungeon))
			select p.Key).Order().ToArray();
		if (Worlds.Length == 0)
		{
			throw Bad("world directory");
		}
		int[] worlds2 = Worlds;
		foreach (int key2 in worlds2)
		{
			Read(worlds[key2]);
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
		IReadOnlyList<PvfToken> Read(string text3)
		{
			if (!sources.TryGetValue(text3, out IReadOnlyList<PvfToken> value))
			{
				value = (sources[text3] = read(text3));
			}
			return value;
		}
	}

	private static int[][] Rows(IReadOnlyList<PvfToken> tokens, int width)
	{
		if (tokens.Count % width != 0 || tokens.Any((PvfToken t) => !t.IsInteger))
		{
			throw Bad("integer rows");
		}
		return tokens.Select((PvfToken t) => t.Bits).Chunk(width).ToArray();
	}

	private static InvalidDataException Bad(string field)
	{
		return new InvalidDataException("Invalid current Arbitrator " + field);
	}
}
