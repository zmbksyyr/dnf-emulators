using System;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed record DropRateState(Guid Revision, DropPercentages Defaults, DungeonDropOverride[] Overrides, WisdomRewardRates Wisdom)
{
	public bool EarlySkillCustomization { get; init; }

	public DungeonAccessSettings Access { get; set; } = new DungeonAccessSettings();

	public DungeonDropProfile[] Profiles { get; set; } = Array.Empty<DungeonDropProfile>();

	public DropPercentages TraditionalHell { get; set; } = new DropPercentages();

	public DropPercentages Normal105 { get; set; } = new DropPercentages();

	public CosmoRewardRates Cosmo { get; set; } = new CosmoRewardRates(0m, 0m);

	public void Validate()
	{
		if ((object)Access == null || Profiles == null || Profiles.Length > 8192)
		{
			throw new ArgumentException("全局配置不完整或副本配置过多。");
		}
		HashSet<(int, int?)> hashSet = new HashSet<(int, int?)>();
		DungeonDropProfile[] profiles = Profiles;
		foreach (DungeonDropProfile dungeonDropProfile in profiles)
		{
			bool flag = (object)dungeonDropProfile == null || dungeonDropProfile.DungeonId <= 0;
			if (!flag)
			{
				bool flag2;
				switch (dungeonDropProfile.Difficulty)
				{
				default:
					flag2 = true;
					break;
				case null:
				case 0:
				case 1:
				case 2:
				case 3:
				case 4:
					flag2 = false;
					break;
				}
				flag = flag2;
			}
			if (flag || (object)dungeonDropProfile.Ground == null || (object)dungeonDropProfile.Cards == null || !hashSet.Add((dungeonDropProfile.DungeonId, dungeonDropProfile.Difficulty)))
			{
				throw new ArgumentException("副本配置的地图、难度无效或重复。");
			}
			dungeonDropProfile.Ground.Validate();
			dungeonDropProfile.Cards.Validate();
			dungeonDropProfile.Wisdom?.Validate();
			dungeonDropProfile.Cosmo?.Validate();
			dungeonDropProfile.Arbitrator?.Validate();
			Dictionary<int, decimal>[] array = new Dictionary<int, decimal>[2] { dungeonDropProfile.GroundEquipmentItems, dungeonDropProfile.CardEquipmentItems };
			foreach (Dictionary<int, decimal> dictionary in array)
			{
				if (dictionary != null && (dictionary.Count > 2048 || dictionary.Any((KeyValuePair<int, decimal> r) =>
				{
					bool flag3 = r.Key <= 0;
					if (!flag3)
					{
						decimal value = r.Value;
						bool flag4 = ((value < 0m || value > 100m) ? true : false);
						flag3 = flag4;
					}
					return flag3;
				}) || (dictionary.Count > 0 && dictionary.Values.Sum() != 100m)))
				{
					throw new ArgumentException("装备物品概率必须在0到100之间，非空物品池合计100%，最多2048件。");
				}
			}
			WisdomMaterialRule[][] array2 = new WisdomMaterialRule[2][] { dungeonDropProfile.SpecialGroundMaterials, dungeonDropProfile.SpecialClearMaterials };
			foreach (WisdomMaterialRule[] array3 in array2)
			{
				if (array3 != null)
				{
					new WisdomRewardRates(0m, 0m)
					{
						Materials = array3
					}.Validate();
				}
			}
			WisdomMaterialRule[]? specialClearMaterials = dungeonDropProfile.SpecialClearMaterials;
			if (specialClearMaterials != null && specialClearMaterials.Select((WisdomMaterialRule r) => r.ItemId).Distinct().Count() > 8)
			{
				throw new ArgumentException("结算材料最多8种，以符合客户端奖励展示容量。");
			}
		}
		if ((object)Defaults == null || (object)Wisdom == null || (object)Cosmo == null || Overrides == null || Overrides.Length > 512)
		{
			throw new ArgumentException("掉落配置不完整或覆盖条目过多。");
		}
		if ((object)TraditionalHell == null || (object)Normal105 == null)
		{
			throw new ArgumentException("玩法配置不能为空。");
		}
		Defaults.Validate();
		Wisdom.Validate();
		Cosmo.Validate();
		TraditionalHell.Validate();
		Normal105.Validate();
		HashSet<(int, int?)> hashSet2 = new HashSet<(int, int?)>();
		DungeonDropOverride[] overrides = Overrides;
		foreach (DungeonDropOverride dungeonDropOverride in overrides)
		{
			bool flag = (object)dungeonDropOverride == null || dungeonDropOverride.DungeonId <= 0;
			if (!flag)
			{
				bool flag2;
				switch (dungeonDropOverride.Difficulty)
				{
				default:
					flag2 = true;
					break;
				case null:
				case 0:
				case 1:
				case 2:
				case 3:
				case 4:
					flag2 = false;
					break;
				}
				flag = flag2;
			}
			if (flag || (object)dungeonDropOverride.Rates == null || !hashSet2.Add((dungeonDropOverride.DungeonId, dungeonDropOverride.Difficulty)))
			{
				throw new ArgumentException("地图/难度覆盖无效或重复。");
			}
			dungeonDropOverride.Rates.Validate();
		}
		foreach (int dungeon in Overrides.Select((DungeonDropOverride r) => r.DungeonId).Distinct())
		{
			int difficulty;
			for (difficulty = 0; difficulty < 5; difficulty++)
			{
				DropPercentages.ValidateTotal((int r) => Quality((uint)dungeon, difficulty, r));
			}
		}
	}

	public DungeonDropProfile? Profile(uint dungeon, int difficulty)
	{
		return Profiles.FirstOrDefault((DungeonDropProfile p) => p.DungeonId == dungeon && p.Difficulty == difficulty) ?? Profiles.FirstOrDefault((DungeonDropProfile p) => p.DungeonId == dungeon && !p.Difficulty.HasValue);
	}

	public decimal? Percent(uint dungeon, int difficulty, int channel)
	{
		DungeonDropProfile dungeonDropProfile = Profile(dungeon, difficulty);
		if ((object)dungeonDropProfile != null && dungeonDropProfile.Custom)
		{
			decimal? result;
			switch (channel)
			{
			case 2:
				result = dungeonDropProfile.Ground.Equipment;
				break;
			case 1:
			case 3:
				result = dungeonDropProfile.Ground.Material;
				break;
			case 4:
				result = dungeonDropProfile.Cards.Equipment;
				break;
			default:
				result = null;
				break;
			}
			return result;
		}
		return null;
	}

	public decimal? Quality(uint dungeon, int difficulty, int rarity, bool normal105 = false)
	{
		DungeonDropProfile dungeonDropProfile = Profile(dungeon, difficulty);
		if ((object)dungeonDropProfile == null)
		{
			if (!normal105)
			{
				return LegacyQuality(dungeon, difficulty, rarity);
			}
			return Normal105.Quality(rarity);
		}
		if (!dungeonDropProfile.Custom)
		{
			return null;
		}
		return dungeonDropProfile.Ground.Quality(rarity);
	}

	private decimal? LegacyQuality(uint dungeon, int difficulty, int rarity)
	{
		return Overrides.FirstOrDefault((DungeonDropOverride r) => r.DungeonId == dungeon && r.Difficulty == difficulty)?.Rates.Quality(rarity) ?? Overrides.FirstOrDefault((DungeonDropOverride r) => r.DungeonId == dungeon && !r.Difficulty.HasValue)?.Rates.Quality(rarity) ?? Defaults.Quality(rarity);
	}

	public decimal? CardQuality(uint dungeon, int difficulty, int rarity, bool normal105 = false)
	{
		DungeonDropProfile dungeonDropProfile = Profile(dungeon, difficulty);
		if ((object)dungeonDropProfile == null)
		{
			return Quality(dungeon, difficulty, rarity, normal105);
		}
		if (!dungeonDropProfile.Custom)
		{
			return null;
		}
		return dungeonDropProfile.Cards.Quality(rarity);
	}

	public int Rate(uint dungeon, int difficulty, int channel, int pvf)
	{
		decimal? num = Percent(dungeon, difficulty, channel);
		if (num.HasValue)
		{
			decimal valueOrDefault = num.GetValueOrDefault();
			return decimal.ToInt32(decimal.Round(valueOrDefault * 100m));
		}
		return pvf;
	}

	public bool HasQualities(uint dungeon, int difficulty, bool normal105 = false)
	{
		return Enumerable.Range(0, 9).Any((int r) => Quality(dungeon, difficulty, r, normal105).HasValue);
	}
}
