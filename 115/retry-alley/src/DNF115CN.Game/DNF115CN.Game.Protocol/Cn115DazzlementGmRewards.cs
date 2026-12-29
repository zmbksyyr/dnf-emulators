using System;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed record Cn115DazzlementGmRewards(DropPercentages Rates, Dictionary<int, decimal>? EquipmentItems, Cn115GmMaterialRules? Materials)
{
	public Cn115DazzlementGmRewards Copy(PvfDazzlementCatalog rules, int dungeon)
	{
		Rates.Validate();
		PvfDazzlementCatalog.Pool pool = rules.Pools[rules.Variants[dungeon].Type];
		HashSet<int> allowed = (from r in pool.Items
			where rules.EquipmentRarities.ContainsKey(r.Item)
			select r.Item).ToHashSet();
		Dictionary<int, decimal> equipmentItems = EquipmentItems;
		if (equipmentItems != null && (equipmentItems.Count > 2048 || equipmentItems.Any(delegate(KeyValuePair<int, decimal> r)
		{
			bool flag = !allowed.Contains(r.Key);
			if (!flag)
			{
				decimal value = r.Value;
				bool flag2 = ((value < 0m || value > 100m) ? true : false);
				flag = flag2;
			}
			return flag;
		}) || (equipmentItems.Count > 0 && equipmentItems.Values.Sum() != 100m)))
		{
			throw new ArgumentException("眩惑装备配置超出当前副本PVF池，或权重合计不为100%。");
		}
		Cn115GmMaterialRules cn115GmMaterialRules = Materials?.Copy();
		if ((object)cn115GmMaterialRules != null)
		{
			int num = (from r in cn115GmMaterialRules.Rules
				where r.ItemId != rules.Material && r.ChancePercent > 0m
				select r.ItemId).Distinct().Count();
			decimal? equipment = Rates.Equipment;
			if (num + ((!((equipment.GetValueOrDefault() == 0m) & equipment.HasValue) && allowed.Any(delegate(int id)
			{
				decimal? num2 = Rates.Quality(rules.EquipmentRarities[id]);
				return !((num2.GetValueOrDefault() == 0m) & num2.HasValue) && (EquipmentItems == null || EquipmentItems.GetValueOrDefault(id) > 0m);
			})) ? pool.Count : 0) > 3)
			{
				throw new ArgumentException("115CN眩惑每层保管最多3条物品；自定义额外材料与可能生成的装备合计不能超过3条。原生基本材料单独累计。");
			}
		}
		return new Cn115DazzlementGmRewards(Rates, (EquipmentItems == null) ? null : new Dictionary<int, decimal>(EquipmentItems), cn115GmMaterialRules);
	}

	public PvfDazzlementCatalog.Reward? Choose(PvfDazzlementCatalog rules, PvfDazzlementCatalog.Pool pool, Random random)
	{
		PvfDazzlementCatalog.Reward[] array = pool.Items;
		decimal? equipment = Rates.Equipment;
		if (equipment.HasValue)
		{
			decimal valueOrDefault = equipment.GetValueOrDefault();
			if (array.Any(Gear))
			{
				bool hit = Cn115GmDropRules.Wins(valueOrDefault, random);
				array = array.Where((PvfDazzlementCatalog.Reward r) => Gear(r) == hit).ToArray();
			}
		}
		uint num = PvfMonsterDrops.Choose(array.Select((PvfDazzlementCatalog.Reward r, int i) => new long[2]
		{
			i + 1,
			r.Weight
		}).ToArray(), random);
		if (num == 0)
		{
			return null;
		}
		PvfDazzlementCatalog.Reward reward = array[num - 1];
		if (Gear(reward) && (EquipmentItems != null || Enumerable.Range(0, 9).Any((int r) => Rates.Quality(r).HasValue)))
		{
			uint item = Cn115GmDropRules.Choose((from r in array.Where(Gear)
				select new long[2] { r.Item, r.Weight }).ToArray(), (uint id) => rules.EquipmentRarities.GetValueOrDefault((int)id, -1), Rates.Quality, EquipmentItems, random);
			if (item == 0)
			{
				return null;
			}
			PvfDazzlementCatalog.Reward[] array2 = array.Where((PvfDazzlementCatalog.Reward r) => r.Item == item).ToArray();
			uint num2 = PvfMonsterDrops.Choose(array2.Select((PvfDazzlementCatalog.Reward r, int i) => new long[2]
			{
				i + 1,
				r.Weight
			}).ToArray(), random);
			reward = array2[num2 - 1];
		}
		return reward;
		bool Gear(PvfDazzlementCatalog.Reward row)
		{
			return rules.EquipmentRarities.ContainsKey(row.Item);
		}
	}

	public static Cn115DazzlementGmRewards? Capture(PvfDazzlementCatalog rules, int dungeon, DungeonDropProfile? profile)
	{
		if ((object)profile != null && profile.Custom)
		{
			return new Cn115DazzlementGmRewards(profile.Cards, profile.CardEquipmentItems, Cn115GmMaterialRules.Capture(profile)).Copy(rules, dungeon);
		}
		return null;
	}
}
