using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfOrdinaryRewards
{
	public sealed record Data(uint[] Experience, int[][] Rates, int[][] Rarity, double[][] TypeBonus, int[][] Gold, int[][] GradeWindows, long[][] Items)
	{
		public double ClearGoldMultiplier { get; set; }

		public double[]? ClearGoldMultipliers { get; set; }

		public double[][]? DifficultyBonus { get; set; }

		public PvfMonsterDrops.Sources? DropSources { get; set; }

		public PvfDungeonDrops.Data? DungeonDrops { get; set; }
	}

	public sealed record Reward(uint Item, uint Count);

	private readonly Data _data;

	private readonly ConcurrentDictionary<(int Level, int Rarity, bool Material), long[][]> _pools = new ConcurrentDictionary<(int, int, bool), long[][]>();

	private readonly long _missingCreationWeight;

	private readonly PvfDungeonDrops? _dungeons;

	public Cn115GmDropRules? GmDrops { get; set; }

	public Func<uint, int>? EquipmentRarity { get; set; }

	public Func<uint, bool>? IsStackable { get; set; }

	public Cn110WeaponBias? WeaponBias { get; set; }

	public Data Tables => _data;

	public PvfOrdinaryRewards(string path, long missingCreationWeight = 1L)
		: this(PvfCatalogInput.Read(path), missingCreationWeight)
	{
	}

	public PvfOrdinaryRewards(JsonElement source, long missingCreationWeight = 1L)
	{
		if (missingCreationWeight < 0 || missingCreationWeight > 1000000)
		{
			throw new ArgumentOutOfRangeException("missingCreationWeight");
		}
		_missingCreationWeight = missingCreationWeight;
		_data = source.Deserialize<Data>(new JsonSerializerOptions
		{
			PropertyNameCaseInsensitive = true
		}) ?? throw new InvalidDataException("Missing ordinary rewards");
		if (_data.Experience.Length == 300 && !_data.Experience.Any((uint v) => v == 0) && !_data.Rates.Any((int[] r) => r.Length != 7 || r[0] > r[1]) && _data.Rarity.Length >= 1 && !_data.Rarity.Any((int[] r) => r.Length != 9) && _data.TypeBonus.Length == 5 && !_data.TypeBonus.Any((double[] r) => r.Length != 4 || r.Any((double v) => !double.IsFinite(v) || v < 0.0)) && _data.Gold.Length != 0 && !_data.Gold.Any((int[] r) => r.Length != 3 || r[1] < 1 || r[2] < 1) && !_data.GradeWindows.Any((int[] r) => r.Length != 3) && !_data.Items.Any((long[] r) => r.Length != 4 || r[0] <= 0 || r[0] > uint.MaxValue || r[3] < 0))
		{
			double[][] difficultyBonus = _data.DifficultyBonus;
			if (difficultyBonus == null || (difficultyBonus.Length == 5 && !difficultyBonus.Any((double[] r) => r.Length != 5 || r.Any((double v) => !double.IsFinite(v) || v < 0.0))))
			{
				PvfDungeonDrops.Data dungeonDrops = _data.DungeonDrops;
				_dungeons = (((object)dungeonDrops != null) ? new PvfDungeonDrops(dungeonDrops) : null);
				return;
			}
		}
		throw new InvalidDataException("Invalid ordinary reward tables");
	}

	public IReadOnlyList<Reward> RollAuthored(uint monster, byte level, byte difficulty, byte dungeonLevel, uint dungeon, Random random)
	{
		PvfMonsterDrops.Sources dropSources = _data.DropSources;
		if ((object)dropSources == null)
		{
			return Array.Empty<Reward>();
		}
		return PvfMonsterDrops.Roll(dropSources, monster, level, difficulty, dungeonLevel, dungeon, random, includeWorld: false).ToArray();
	}

	public uint Experience(byte level)
	{
		if (level != 0)
		{
			return _data.Experience[level - 1];
		}
		return 0u;
	}

	private long[][] Pool(byte level, int rarity, bool material = false)
	{
		return _pools.GetOrAdd((level, rarity, material), ((int Level, int Rarity, bool Material) key) =>
		{
			int[] window = _data.GradeWindows.SingleOrDefault((int[] r) => r[0] == key.Level);
			long[][] source = ((!key.Material) ? _data.Items : (_data.DropSources?.Stackables ?? Array.Empty<long[]>()));
			return (window != null) ? (from r in source
				where r[2] == key.Rarity && r[1] >= Math.Max(1, key.Level - window[1]) && r[1] <= key.Level + window[2]
				select new long[4]
				{
					r[0],
					r[1],
					r[2],
					(r[3] == 0L && !key.Material) ? _missingCreationWeight : r[3]
				} into r
				where r[3] > 0
				select r).ToArray() : Array.Empty<long[]>();
		});
	}

	public uint[] EquipmentCandidates(byte level, int rarity)
	{
		return (from r in Pool(level, rarity)
			select checked((uint)r[0])).ToArray();
	}

	public long[][] EquipmentWeights(byte level, int rarity)
	{
		return (from r in Pool(level, rarity)
			select new long[2]
			{
				r[0],
				r[3]
			}).ToArray();
	}

	public uint ClearGold(byte level, Random random, byte difficulty = 0, uint dungeon = 0u)
	{
		double[] clearGoldMultipliers = _data.ClearGoldMultipliers;
		double num = ((clearGoldMultipliers != null && difficulty < clearGoldMultipliers.Length) ? clearGoldMultipliers[difficulty] : _data.ClearGoldMultiplier);
		if (!double.IsFinite(num) || num <= 0.0)
		{
			throw new InvalidDataException("Missing PVF clear gold multiplier");
		}
		byte basis = _dungeons?.GoldBasis(dungeon, level) ?? level;
		int[] array = _data.Gold.LastOrDefault((int[] r) => r[0] <= basis);
		if (array != null)
		{
			return checked((uint)Math.Floor((double)random.Next(Math.Min(array[1], array[2]), Math.Max(array[1], array[2]) + 1) * num));
		}
		return 0u;
	}

	public IReadOnlyList<Reward> Roll(byte level, byte rank, Random random)
	{
		return Roll(0u, level, rank, 0, level, 0u, random);
	}

	public IReadOnlyList<Reward> Roll(uint monster, byte level, byte rank, byte difficulty, byte dungeonLevel, uint dungeon, Random random, bool includeItems = true, bool includeGold = true, CharacterRecord? character = null, DropRateState? frozenDropRates = null)
	{
		if (level == 0 || rank > 3 || difficulty > 4)
		{
			return Array.Empty<Reward>();
		}
		int[] rates = _data.Rates.SingleOrDefault((int[] r) => level >= r[0] && level <= r[1]);
		byte goldLevel = _dungeons?.GoldBasis(dungeon, level) ?? level;
		int[] goldRates = _data.Rates.SingleOrDefault((int[] r) => goldLevel >= r[0] && goldLevel <= r[1]);
		List<Reward> list = new List<Reward>();
		DropRateState gm = frozenDropRates ?? GmDrops?.Snapshot;
		bool normal105 = GmDrops?.IsNormal105(dungeon) ?? false;
		DungeonDropProfile dungeonDropProfile = gm?.Profile(dungeon, difficulty);
		int[] array = _data.Gold.LastOrDefault((int[] r) => r[0] <= goldLevel);
		if (includeGold && array != null && Wins(0))
		{
			list.Add(new Reward(0u, checked((uint)Math.Max(1.0, Math.Floor((double)random.Next(Math.Min(array[1], array[2]), Math.Max(array[1], array[2]) + 1) * Bonus(0))))));
		}
		if (!includeItems)
		{
			return list;
		}
		PvfDungeonDrops.Profile profile = _dungeons?.Find(dungeon, difficulty);
		for (int num = 1; num <= (((object)profile == null) ? 3 : 2); num++)
		{
			if (!Wins(num))
			{
				continue;
			}
			if ((object)profile != null)
			{
				long[][] array2 = _dungeons.Pool(dungeon, difficulty, monster, num == 2);
				uint num2 = ((num == 2 && (object)gm != null && EquipmentRarity != null) ? Cn115GmDropRules.Choose(array2, EquipmentRarity, (int r) => gm.Quality(dungeon, difficulty, r, normal105), ((object)dungeonDropProfile != null && dungeonDropProfile.Custom) ? dungeonDropProfile.GroundEquipmentItems : null, random, dungeonDropProfile?.Custom ?? false) : PvfMonsterDrops.Choose(array2, random));
				if (num == 2 && num2 != 0)
				{
					list.Add(new Reward(Bias(num2, array2), 1u));
				}
				else if (num == 1)
				{
					list.AddRange(_dungeons.Expand(num2, random));
				}
				continue;
			}
			if (num == 2 && (object)gm != null && (gm.HasQualities(dungeon, difficulty, normal105) || ((object)dungeonDropProfile != null && dungeonDropProfile.Custom && dungeonDropProfile.GroundEquipmentItems != null)))
			{
				int num3 = Cn115GmDropRules.ChooseRarity(_data.Rarity[0], (int r) => Pool(level, r).Length != 0, (int r) => gm.Quality(dungeon, difficulty, r, normal105), random, dungeonDropProfile?.Custom ?? false);
				if (num3 >= 0)
				{
					uint num4 = PvfMonsterDrops.Choose(Cn115GmDropRules.ItemPool((from r in Pool(level, num3)
						select new long[2]
						{
							r[0],
							r[3]
						}).ToArray(), ((object)dungeonDropProfile != null && dungeonDropProfile.Custom) ? dungeonDropProfile.GroundEquipmentItems : null), random);
					if (num4 != 0)
					{
						list.Add(new Reward(Bias(num4, EquipmentWeights(level, num3)), 1u));
					}
				}
				continue;
			}
			int roll = random.Next(1, 1000001);
			int rarity = Array.FindIndex(_data.Rarity[0], (int value) => roll <= value);
			long[][] array3 = Pool(level, rarity, num != 2);
			long num5 = array3.Sum((long[] r) => r[3]);
			if (num5 <= 0)
			{
				continue;
			}
			long num6 = random.NextInt64(num5);
			long[][] array4 = array3;
			foreach (long[] array5 in array4)
			{
				if ((num6 -= array5[3]) < 0)
				{
					list.Add(new Reward(num == 2 ? Bias(checked((uint)array5[0]), array3.Select(r => new long[] { r[0], r[3] }).ToArray()) : checked((uint)array5[0]), 1u));
					break;
				}
			}
		}
		PvfMonsterDrops.Sources dropSources = _data.DropSources;
		if ((object)dropSources != null)
		{
			list.AddRange(PvfMonsterDrops.Roll(dropSources, monster, level, difficulty, dungeonLevel, dungeon, random));
		}
		if (rank == 3 && (object)dungeonDropProfile != null && dungeonDropProfile.Custom)
		{
			WisdomMaterialRule[] specialGroundMaterials = dungeonDropProfile.SpecialGroundMaterials;
			if (specialGroundMaterials != null)
			{
				if (IsStackable == null)
				{
					throw new InvalidDataException("GM boss material override requires the current item catalog");
				}
				list.RemoveAll((Reward r) => r.Item != 0 && IsStackable(r.Item));
				list.AddRange(from r in Cn115GmDropRules.Materials(specialGroundMaterials, random)
					group r by r.Item into g
					select new Reward(g.Key, checked((uint)g.Sum((PvfContentRewardRecipe.Selection r) => r.Count))));
			}
		}
		return list;
        uint Bias(uint selected, long[][] pool) =>
            dungeonDropProfile?.Custom == true && dungeonDropProfile.GroundEquipmentItems != null
                ? selected : WeaponBias?.Rebalance(selected, pool, random, character) ?? selected;
		double Bonus(int channel)
		{
			double[][]? difficultyBonus = _data.DifficultyBonus;
			if (difficultyBonus == null)
			{
				return 1.0;
			}
			return difficultyBonus[channel][difficulty];
		}
		bool Wins(int channel)
		{
			decimal? num8 = gm?.Percent(dungeon, difficulty, channel);
			if (!num8.HasValue)
			{
				int[] array6 = ((channel == 0) ? goldRates : rates);
				if (array6 != null)
				{
					return (double)random.Next(10000) < Math.Clamp((double)array6[channel + 2] * _data.TypeBonus[channel][rank] * Bonus(channel), 0.0, 10000.0);
				}
				return false;
			}
			decimal valueOrDefault = num8.GetValueOrDefault();
			return Cn115GmDropRules.Wins(valueOrDefault, random);
		}
	}
}
