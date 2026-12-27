using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfOrdinaryCardCatalog
{
	public sealed record SpecialGroup(int[] Types, int[][] Items);

	public sealed record Data(Dictionary<string, int[][]> Profiles, int[] DifficultyBonus, int[] ItemTypes, int[] Rarity, int[][] GradeWindows, int[][] MapRates, int[][] PaidCosts, double PaidRate, int[][] PaidBlank, Dictionary<int, SpecialGroup> SpecialGroups);

	private readonly PvfOrdinaryRewards.Data ordinary;

	private readonly PvfGameContent content;

	private readonly Cn115GmDropRules? gm;

	private readonly PvfDungeonDrops? drops;

	private readonly ConcurrentDictionary<(int, int), long[][]> equipment = new ConcurrentDictionary<(int, int), long[][]>();

	private readonly ConcurrentDictionary<uint, int> rarities = new ConcurrentDictionary<uint, int>();

	public Cn110WeaponBias? WeaponBias { get; set; }

	public Data Tables { get; }

	public int Rarity(uint id)
	{
		return rarities.GetOrAdd(id, (uint item) =>
		{
			PvfContentRecord pvfContentRecord = content.Items.FindEquipment(item);
			return ((object)pvfContentRecord == null) ? (-1) : checked((int)PvfNpcShopCatalog.Scalar(pvfContentRecord, "[rarity]"));
		});
	}

	public PvfOrdinaryCardCatalog(PvfGameContent content, Cn115GmDropRules? gm = null)
	{
		this.content = content;
		WeaponBias = Cn110WeaponBias.ForContent(content);
		this.gm = gm;
		ordinary = new PvfOrdinaryRewards(content.OrdinaryRewards, 1L).Tables;
		PvfDungeonDrops.Data dungeonDrops = ordinary.DungeonDrops;
		drops = (((object)dungeonDrops != null) ? new PvfDungeonDrops(dungeonDrops) : null);
		IReadOnlyList<PvfToken> tokens = content.Source.Read("etc/itemdropinfo_clearreward.etc");
		Dictionary<string, List<int>> dictionary = new Dictionary<string, List<int>>();
		List<int> list = null;
		foreach (PvfToken item in PvfSpecialFields.Field(tokens, "drop prob"))
		{
			if (item.Kind == 6)
			{
				string text = item.Text;
				if (text != null)
				{
					dictionary.Add(text, list = new List<int>());
					continue;
				}
			}
			if (item.IsInteger && list != null)
			{
				list.Add(item.Bits);
				continue;
			}
			throw new InvalidDataException("Invalid CN card profile");
		}
		int count = PvfSpecialFields.Integer(tokens, "drop prob count");
		if (count <= 0 || dictionary.Values.Any((List<int> p) => p.Count != count * 4))
		{
			throw new InvalidDataException("Invalid CN card profile width");
		}
		Dictionary<int, SpecialGroup> dictionary2 = new Dictionary<int, SpecialGroup>();
		foreach (IReadOnlyList<PvfToken> item2 in PvfSpecialFields.Blocks(tokens, "specific goldcard group"))
		{
			int? num = null;
			int[] types = Array.Empty<int>();
			foreach (PvfSection item3 in PvfTokens.Sections(item2, quotedLabels: false))
			{
				if (item3.Name == "reward group")
				{
					num = item3.Integers.Single();
				}
				if (item3.Name == "reward dungeon type list")
				{
					types = item3.Integers;
				}
				if (item3.Name == "reward item list" && num.HasValue)
				{
					int valueOrDefault = num.GetValueOrDefault();
					if (item3.Values.Any((PvfToken t) => !t.IsInteger) || item3.Integers.Length % 3 != 0)
					{
						throw new InvalidDataException("Invalid CN special cards");
					}
					dictionary2.Add(valueOrDefault, new SpecialGroup(types, item3.Integers.Chunk(3).ToArray()));
				}
			}
		}
		PvfToken pvfToken = PvfSpecialFields.Field(tokens, "gold card create rate").Single();
		float num2;
		if (!pvfToken.IsInteger)
		{
			if (pvfToken.Kind != 2)
			{
				throw new InvalidDataException("Invalid CN paid rate");
			}
			num2 = pvfToken.Single;
		}
		else
		{
			num2 = pvfToken.Bits;
		}
		double num3 = num2;
		Tables = new Data(dictionary.ToDictionary((KeyValuePair<string, List<int>> p) => p.Key, (KeyValuePair<string, List<int>> p) => p.Value.Chunk(4).ToArray()), Rows("dungeon difficulty drop bonusrate", 5).Single(), Rows("drop item type prob", 4).Single(), Rows("basis of rarity dicision", 9).Single(), Rows("item drop ref table", 3), Rows("reward item rate per map max count", 2), Rows("gold card cost table", 2), num3, Rows("gold card blank item", 3), dictionary2);
		if (!double.IsFinite(num3) || num3 < 0.0 || Tables.PaidCosts.Any((int[] r) => r[1] < 0) || Tables.Rarity.Any((int v) => v < 0))
		{
			throw new InvalidDataException("Invalid CN card bounds");
		}
		int[][] Rows(string name, int width)
		{
			int[] array = PvfSpecialFields.Integers(tokens, name);
			if ((array.Length == 0 && name != "gold card blank item") || array.Length % width != 0)
			{
				throw new InvalidDataException("Invalid CN card table: " + name);
			}
			return array.Chunk(width).ToArray();
		}
	}

	public long[][] Pool(int level, int rarity)
	{
		return equipment.GetOrAdd((level, rarity), ((int, int) key) =>
		{
			int[] window = Tables.GradeWindows.SingleOrDefault((int[] r) => r[0] == key.Item1);
			return (window != null) ? (from r in ordinary.Items
				where r[2] == key.Item2 && r[1] >= Math.Max(1, key.Item1 - window[1]) && r[1] < key.Item1 + window[2] && r[3] > 0
				select new long[2]
				{
					r[0],
					r[3]
				}).ToArray() : Array.Empty<long[]>();
		});
	}

	public long[][] Candidates(uint dungeon, byte difficulty, int level)
	{
		if ((object)drops?.Find(dungeon, difficulty) == null)
		{
			return Enumerable.Range(0, 9).SelectMany((int r) => Pool(level, r)).ToArray();
		}
		return drops.Pool(dungeon, difficulty, 0u, equipment: true);
	}

	public int[][]? Dedicated(QuestAdventureProfile run, bool paid)
	{
		if ((object)drops?.Find(run.Id, run.Difficulty) != null)
		{
			return null;
		}
		int[] array = Tables.Profiles[paid ? "event" : "default"].FirstOrDefault((int[] r) => r[0] <= run.BasisLevel && run.BasisLevel <= r[1]);
		if (array == null || array.Length < 4 || array[3] == 0)
		{
			return null;
		}
		int value = ((!((PvfSpecialFields.Field(content.Source.Read(content.Documents.Resolve("dungeon", content.Documents.Index("dungeon")[(int)run.Id])), "dungeon type").FirstOrDefault()?.Text ?? "dungeon") == "dungeon")) ? (-1) : 0);
		if (!Tables.SpecialGroups.TryGetValue(array[3], out SpecialGroup value2) || !value2.Types.Contains(value))
		{
			return Array.Empty<int[]>();
		}
		return value2.Items;
	}

	public long[][] Candidates(QuestAdventureProfile run, bool paid)
	{
		int[][] array = Dedicated(run, paid);
		if (array == null)
		{
			return Candidates(run.Id, run.Difficulty, run.BasisLevel);
		}
		return (from r in array
			where Rarity((uint)r[0]) >= 0
			select new long[2]
			{
				r[0],
				r[1]
			}).ToArray();
	}

	public static PvfContentRewardRecipe.Selection? ChooseSpecial(int[][] rows, Func<uint, int> rarity, Func<int, decimal?> qualities, IReadOnlyDictionary<int, decimal>? items, Random random, bool strict)
	{
		uint num = Cn115GmDropRules.Choose(rows.Select((int[] r, int i) => new long[2]
		{
			i + 1,
			r[1]
		}).ToArray(), (uint index) => rarity((uint)rows[index - 1][0]), qualities, null, random, strict);
		if (num == 0)
		{
			return null;
		}
		int[] array = rows[num - 1];
		int chosenRarity = rarity((uint)array[0]);
		if (items != null && chosenRarity >= 0)
		{
			uint id = PvfMonsterDrops.Choose(Cn115GmDropRules.ItemPool((from r in rows
				where rarity((uint)r[0]) == chosenRarity
				select new long[2]
				{
					r[0],
					r[1]
				}).ToArray(), items), random);
			if (id == 0)
			{
				return null;
			}
			array = rows.First((int[] r) => r[0] == id);
		}
		return new PvfContentRewardRecipe.Selection((uint)array[0], (uint)array[2], null);
	}

	public double Exploration(int visited, int total)
	{
		int[]? array = Tables.MapRates.LastOrDefault((int[] r) => r[0] <= Math.Max(1, total));
		return (double)((array != null) ? array[1] : 10000) / 10000.0 * Math.Clamp((double)visited / (double)Math.Max(1, total), 0.0, 1.0);
	}

	public uint Cost(int level)
	{
		int[]? array = Tables.PaidCosts.LastOrDefault((int[] r) => r[0] <= level);
		return checked((uint)((array != null) ? array[1] : 0));
	}

	public decimal NativeTrigger(QuestAdventureProfile run, int visited, bool paid)
	{
		if (run.DisableCardReward || run.IsWeiyang)
		{
			return 0m;
		}
		int[]? array = (Tables.Profiles.GetValueOrDefault(paid ? "event" : "default") ?? throw new InvalidDataException("Missing CN free/paid profile")).FirstOrDefault((int[] r) => r[0] <= run.BasisLevel && run.BasisLevel <= r[1]);
		double num = (paid ? Tables.PaidRate : Exploration(visited, run.Rooms.Length));
		return (decimal)Math.Clamp((double)((array != null) ? array[2] : 0) * num + (double)Tables.DifficultyBonus[run.Difficulty], 0.0, 10000.0) / 100m;
	}

	public PvfContentRewardRecipe.Selection[] Roll(QuestAdventureProfile run, int visited, bool paid, Random random, CharacterRecord? character = null, DropRateState? frozenDropRates = null)
	{
		if (run.DisableCardReward || run.IsWeiyang)
		{
			return Array.Empty<PvfContentRewardRecipe.Selection>();
		}
		DropRateState state = frozenDropRates ?? gm?.Snapshot;
		DungeonDropProfile configured = state?.Profile(run.Id, run.Difficulty);
		bool normal105 = content.Documents.Index("dungeon").TryGetValue((int)run.Id, out string value) && PvfGmDropCatalog.IsNormal105(value);
		Dictionary<int, decimal> items = (((object)configured != null && configured.Custom) ? configured.CardEquipmentItems : null);
		if (Cn115GmDropRules.Wins(state?.Percent(run.Id, run.Difficulty, 4) ?? NativeTrigger(run, visited, paid), random))
		{
			uint num = 0u;
			if ((object)drops?.Find(run.Id, run.Difficulty) != null)
			{
				num = Choose(drops.Pool(run.Id, run.Difficulty, 0u, equipment: true));
			}
			else
			{
				int[][] array = Dedicated(run, paid);
				if (array != null)
				{
					PvfContentRewardRecipe.Selection selection = ChooseSpecial(array, Rarity, (int r) => state?.CardQuality(run.Id, run.Difficulty, r, normal105), items, random, (object)configured != null && configured.Custom);
					if ((object)selection != null)
					{
						return new PvfContentRewardRecipe.Selection[1] { selection };
					}
				}
				else if (PvfMonsterDrops.Choose(Tables.ItemTypes.Select((int v, int i) => new long[2]
				{
					i + 1,
					v
				}).ToArray(), random) == 2)
				{
					int num2 = Cn115GmDropRules.ChooseRarity(Tables.Rarity, (int r) => Pool(run.BasisLevel, r).Length != 0, (int r) => state?.CardQuality(run.Id, run.Difficulty, r, normal105), random, (object)configured != null && configured.Custom);
					if (num2 >= 0)
					{
						num = PvfMonsterDrops.Choose(Cn115GmDropRules.ItemPool(Pool(run.BasisLevel, num2), items), random);
						if (items == null) num = WeaponBias?.Rebalance(num, Pool(run.BasisLevel, num2), random, character) ?? num;
					}
				}
			}
			if (num != 0)
			{
				return new PvfContentRewardRecipe.Selection[1]
				{
					new PvfContentRewardRecipe.Selection(num, 1u, null)
				};
			}
		}
		if (paid && Tables.PaidBlank.Length != 0)
		{
			uint num3 = PvfMonsterDrops.Choose(Tables.PaidBlank.Select((int[] r, int i) => new long[2]
			{
				i + 1,
				r[0]
			}).ToArray(), random);
			if (num3 != 0)
			{
				int[] array2 = Tables.PaidBlank[num3 - 1];
				return new PvfContentRewardRecipe.Selection[1]
				{
					new PvfContentRewardRecipe.Selection((uint)array2[1], (uint)array2[2], null)
				};
			}
		}
		return Array.Empty<PvfContentRewardRecipe.Selection>();
		uint Choose(long[][] pool)
		{
			uint selected = Cn115GmDropRules.Choose(pool, Rarity, (int r) => state?.CardQuality(run.Id, run.Difficulty, r, normal105), items, random, (object)configured != null && configured.Custom);
			return items == null ? WeaponBias?.Rebalance(selected, pool, random, character) ?? selected : selected;
		}
	}
}
