using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfWatcherCatalog
{
	public sealed record Variant(int Dungeon, bool Paid, int Level, int BasisLevel, int Difficulty, int StoneCost, int Fatigue, int MinimumFatigue, int[] MazeWeights, bool RewardCard, bool ResultBoard, bool DisableClearReward);

	public sealed record Pass(int Dungeon, int Item, int Reserved);

	public sealed record Intruder(int Monster, int Reserved, int Level, int X, int Y, int Z);

	public sealed record Chance(int Monster, int Weight);

	public const string Path = "contents/2021/thewatcherofcrack/etc/thewatcherofcrack.etc";

	public int BasicDungeon { get; }

	public int RewardDungeon { get; }

	public int QuestDungeon { get; }

	public int UnlockQuest { get; }

	public int RequiredGauge { get; }

	public int MaximumGauge { get; }

	public int RewardArea { get; }

	public int[] Worlds { get; }

	public FrozenDictionary<int, Variant> Variants { get; }

	public FrozenDictionary<int, int> GaugeEarnings { get; }

	public Intruder[] Intruders { get; }

	public Chance[] BasicChances { get; }

	public Chance[] RewardChances { get; }

	public int[][] Positions { get; }

	public Pass[] Passes { get; }

	public int[] Stones { get; }

	public int[] Dummies { get; }

	public int[] GuaranteedMaps { get; }

	public int[] RewardActors { get; }

	public int[] MaterialActors { get; }

	public int[] HellActors { get; }

	public int[] BreakInDropActors { get; }

	public PvfToken[] UnresolvedSupportDrop { get; }

	public string[] SourcePaths { get; }

	public string Fingerprint { get; }

	public PvfWatcherCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve, IReadOnlyDictionary<int, string> dungeons, IReadOnlyDictionary<int, string> monsters, IReadOnlyDictionary<int, string> worlds)
	{
		PvfWatcherCatalog pvfWatcherCatalog = this;
		Dictionary<string, IReadOnlyList<PvfToken>> sources = new Dictionary<string, IReadOnlyList<PvfToken>>(StringComparer.OrdinalIgnoreCase);
		BasicDungeon = Find("thewatcherofcrack");
		RewardDungeon = Find("leadoftheend");
		QuestDungeon = Find("thewatcherofcrack_q");
		IReadOnlyList<PvfToken> rules = Read("contents/2021/thewatcherofcrack/etc/thewatcherofcrack.etc");
		UnlockQuest = PvfSpecialFields.Integer(rules, "quest index");
		RequiredGauge = PvfSpecialFields.Integer(rules, "watcher gauge required");
		MaximumGauge = PvfSpecialFields.Integer(rules, "watcher gauge max");
		RewardArea = PvfSpecialFields.Integer(rules, "town index");
		if (UnlockQuest <= 0 || RequiredGauge <= 0 || MaximumGauge < RequiredGauge)
		{
			throw Bad("gauge/unlock");
		}
		Read(resolve("quest", UnlockQuest));
		GaugeEarnings = Rows(rules, "watcher gauge earning value", 2).ToFrozenDictionary((int[] r) => r[0], (int[] r) => r[1]);
		if (GaugeEarnings.Any((KeyValuePair<int, int> p) => p.Key <= 0 || p.Value <= 0))
		{
			throw Bad("gauge earning");
		}
		Intruders = (from r in Rows(rules, "break in monster create info", 6)
			select new Intruder(r[0], r[1], r[2], r[3], r[4], r[5])).ToArray();
		if (Intruders.Select((Intruder i) => i.Monster).Distinct().Count() != Intruders.Length || Intruders.Any(delegate(Intruder i)
		{
			bool flag4 = i.Monster <= 0;
			if (!flag4)
			{
				int level = i.Level;
				bool flag5 = ((level < 1 || level > 255) ? true : false);
				flag4 = flag5;
			}
			return flag4;
		}))
		{
			throw Bad("intruder");
		}
		BasicChances = Chances("break in monster prob basic dungeon");
		RewardChances = Chances("break in monster prob reward dungeon");
		Positions = Rows(rules, "the watcher of crack break in monster pos", 4);
		GuaranteedMaps = PvfSpecialFields.Integers(rules, "certain epic drop boss map index");
		RewardActors = PvfSpecialFields.Integers(rules, "hell group drop monster list");
		MaterialActors = PvfSpecialFields.Integers(rules, "etc drop monster list");
		HellActors = PvfSpecialFields.Integers(rules, "hell group monster");
		BreakInDropActors = PvfSpecialFields.Integers(rules, "break in drop monster list");
		UnresolvedSupportDrop = PvfSpecialFields.Blocks(rules, "support drop info").Single().ToArray();
		Dummies = (from p in monsters
			where p.Value.EndsWith("thewatcherofcrack/monster/dummy/dummy.mob", StringComparison.OrdinalIgnoreCase) || p.Value.EndsWith("thewatcherofcrack/monster/dummy1/dummy1.mob", StringComparison.OrdinalIgnoreCase)
			select p.Key).Order().ToArray();
		if (Dummies.Length != 2)
		{
			throw Bad("dummy directory");
		}
		foreach (int item in GaugeEarnings.Keys.Concat(Intruders.Select((Intruder i) => i.Monster)).Concat(Dummies).Concat(RewardActors)
			.Concat(MaterialActors)
			.Concat(HellActors)
			.Distinct())
		{
			Read(resolve("monster", item));
		}
		IReadOnlyList<PvfToken> tokens = Read("etc/detectionstone.etc");
		Stones = PvfSpecialFields.Integers(tokens, "guidance stone list").Append(PvfSpecialFields.Integer(tokens, "default guidance stone index")).Distinct()
			.ToArray();
		Passes = (from r in Rows(Read("etc/freepassitem.etc"), "watcher of crack freepass item", 3)
			select new Pass(r[0], r[1], r[2])).Distinct().ToArray();
		if (Stones.Any((int s) => s <= 0) || Passes.Any((Pass p) => p.Item <= 0 || (p.Dungeon != pvfWatcherCatalog.BasicDungeon && p.Dungeon != pvfWatcherCatalog.RewardDungeon)))
		{
			throw Bad("payment directory");
		}
		foreach (int item2 in Stones.Concat(Passes.Select((Pass p) => p.Item)).Distinct())
		{
			Read(resolve("stackable", item2));
		}
		List<Variant> list = new List<Variant>();
		int[] array = new int[3] { BasicDungeon, RewardDungeon, QuestDungeon };
		foreach (int num2 in array)
		{
			IReadOnlyList<PvfToken> readOnlyList = Read(resolve("dungeon", num2));
			bool flag = num2 != QuestDungeon;
			int[] array2 = PvfSpecialFields.Integers(readOnlyList, "hell party required item count add");
			if (flag && (array2.Length != 2 || array2[0] != -2 || array2[1] <= 0))
			{
				throw Bad("stone cost");
			}
			int[] array3 = (from s in PvfTokens.Sections(readOnlyList, quotedLabels: false)
				where s.Name == "maze chance rate"
				select s).Select(delegate(PvfSection s)
			{
				if (s.Values.Count != 1 || !s.Values[0].IsInteger)
				{
					throw Bad("maze weight");
				}
				return s.Values[0].Bits;
			}).ToArray();
			int num3 = Math.Max(1, readOnlyList.Count((PvfToken t) => t.Kind == 3 && t.Label == "maze info"));
			if (flag && (array3.Length != num3 || array3.Any((int w) => w <= 0)))
			{
				throw Bad("maze weights");
			}
			Variant variant = new Variant(num2, flag, PvfSpecialFields.Integer(readOnlyList, "minimum required level"), PvfSpecialFields.Integer(readOnlyList, "basis level"), PvfSpecialFields.Integer(readOnlyList, "designate dungeon difficulty"), flag ? array2[1] : 0, PvfSpecialFields.OptionalInteger(readOnlyList, "use fatigue only start dungeon").GetValueOrDefault(), PvfSpecialFields.OptionalInteger(readOnlyList, "minimum enter fatigue").GetValueOrDefault(), array3, PvfSpecialFields.Integer(readOnlyList, "reward card") != 0, PvfSpecialFields.Integer(readOnlyList, "result board") != 0, readOnlyList.Any((PvfToken t) => t.Kind == 3 && t.Label == "disable clear reward"));
			bool flag2 = variant.Level <= 0 || variant.BasisLevel <= 0;
			if (!flag2)
			{
				int difficulty = variant.Difficulty;
				bool flag3 = ((difficulty < 0 || difficulty > 4) ? true : false);
				flag2 = flag3;
			}
			if (flag2 || variant.Fatigue < 0 || variant.MinimumFatigue < 0 || variant.MinimumFatigue > variant.Fatigue)
			{
				throw Bad("variant admission");
			}
			list.Add(variant);
		}
		Variants = list.ToFrozenDictionary((Variant v) => v.Dungeon);
		Worlds = (from p in worlds
			where PvfSpecialFields.Blocks(read(p.Value), "dungeon").Any((IReadOnlyList<PvfToken> b) => pvfWatcherCatalog.Variants.Keys.All((int id) => b.Any((PvfToken t) => t.IsInteger && t.Bits == id)))
			select p.Key).Order().ToArray();
		if (Worlds.Length == 0)
		{
			throw Bad("world directory");
		}
		array = Worlds;
		foreach (int key in array)
		{
			Read(worlds[key]);
		}
		Read("etc/helldropepicitemtable.etc");
		SourcePaths = sources.Keys.Order<string>(StringComparer.Ordinal).ToArray();
		Fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(SourcePaths.Select((string p) => new
		{
			path = p,
			tokens = sources[p].Select((PvfToken t) => new
			{
				Kind = t.Kind,
				Bits = ((t.Text == null) ? t.Bits : 0),
				Text = t.Text
			})
		})))).ToLowerInvariant();
		Chance[] Chances(string name)
		{
			Chance[] array4 = (from r in Rows(rules, name, 2)
				select new Chance(r[0], r[1])).ToArray();
			if (array4.Any((Chance c) => c.Weight < 0 || !pvfWatcherCatalog.Intruders.Any((Intruder i) => i.Monster == c.Monster)) || ((IEnumerable<Chance>)array4).Sum((Func<Chance, long>)((Chance c) => c.Weight)) > 1000000)
			{
				throw Bad("intruder weights");
			}
			return array4;
		}
		int Find(string suffix)
		{
			return dungeons.Single<KeyValuePair<int, string>>((KeyValuePair<int, string> p) => p.Value.EndsWith("thewatcherofcrack/dungeon/" + suffix + ".dgn", StringComparison.OrdinalIgnoreCase)).Key;
		}
		IReadOnlyList<PvfToken> Read(string path)
		{
			if (!sources.TryGetValue(path, out IReadOnlyList<PvfToken> value))
			{
				value = (sources[path] = read(path));
			}
			return value;
		}
	}

	private static int[][] Rows(IReadOnlyList<PvfToken> tokens, string name, int width)
	{
		int[] array = PvfSpecialFields.Integers(tokens, name);
		if (array.Length % width != 0)
		{
			throw Bad(name);
		}
		return array.Chunk(width).ToArray();
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Invalid current Watcher " + detail);
	}
}
