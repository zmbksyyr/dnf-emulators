using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115ArbitratorRewards(PvfArbitratorCatalog catalog, PvfArbitratorRewards pools, Cn115ContentRewards rewards, SqliteArbitratorProgressStore progress, Cn115ArbitratorOptions options, Cn115Inventory inventory, PvfEquipmentOptions equipmentOptions, PvfOptionSystemsCatalog growth, Func<uint, PvfContentRewardRecipe> recipe)
{
	public Cn115GmDropRules? GmDrops { get; set; }

	public static uint SafetyRecipe(int effective)
	{
		return effective switch
		{
			2 => 10355987u, 
			3 => 10355988u, 
			4 => 10355989u, 
			_ => throw new ArgumentOutOfRangeException("effective"), 
		};
	}

	private static Random Draw(uint seed, long character, string scope)
	{
		return new Random(BinaryPrimitives.ReadInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"{seed}:arbitrator:{character}:{scope}"))));
	}

	public ArbitratorRun.Reward Prepare(SpecialDungeonOwner owner, byte difficulty, uint seed)
	{
		options.Validate();
		if (!catalog.Difficulties.Contains(difficulty))
		{
			throw new InvalidDataException("Unsupported Arbitrator difficulty");
		}
		DropRateState gm = GmDrops?.Snapshot;
		DungeonDropProfile profile = gm?.Profile((uint)catalog.Dungeon, difficulty);
		ArbitratorRewardRates arbitratorRewardRates = (((object)profile != null && profile.Custom) ? profile.Arbitrator : null);
		decimal? num = (((object)arbitratorRewardRates != null) ? new decimal?(arbitratorRewardRates.EquipmentPercent) : options.EquipmentPercent);
		decimal? num2 = (((object)arbitratorRewardRates != null) ? new decimal?(arbitratorRewardRates.MaterialPercent) : options.MaterialPercent);
		int num3 = arbitratorRewardRates?.EnergyEquipmentCount ?? options.EnergyEquipmentCount;
		decimal[] array = (((object)arbitratorRewardRates == null) ? options.SafetyWeights : new decimal[3] { arbitratorRewardRates.SafetyTwoPercent, arbitratorRewardRates.SafetyThreePercent, arbitratorRewardRates.SafetyFourPercent });
		SavedArbitratorProgress savedArbitratorProgress = progress.Read(owner) ?? throw new InvalidDataException("Missing Arbitrator progress owner");
		int num4 = savedArbitratorProgress.Gauge;
		int num5 = savedArbitratorProgress.Safety;
		Random random = Draw(seed, owner.Character, "equipment");
		List<PvfContentRewardRecipe.Selection> list = new List<PvfContentRewardRecipe.Selection>();
		long[][] array2 = Cn115GmDropRules.ItemPool(pools.Equipment(difficulty), ((object)profile != null && profile.Custom) ? profile.GroundEquipmentItems : null);
		if (num.HasValue)
		{
			decimal valueOrDefault = num.GetValueOrDefault();
			if ((decimal)random.NextInt64(100000000L) < valueOrDefault * 1000000m)
			{
				uint num6 = Choose(array2);
				if (num6 != 0)
				{
					list.Add(new PvfContentRewardRecipe.Selection(num6, 1u, null));
				}
			}
		}
		if (num4 >= catalog.GuideGauge && num3 > 0)
		{
			long[][] array3 = array2.Where((long[] r) => pools.Rarities[checked((uint)r[0])] == 4).ToArray();
			if (array3.Length == 0)
			{
				throw new InvalidDataException("GM装备池没有可用于能量兑换的史诗，请保留史诗或关闭能量兑换。");
			}
			list.Clear();
			for (int num7 = 0; num7 < num3; num7++)
			{
				list.Add(new PvfContentRewardRecipe.Selection(PvfMonsterDrops.Choose(array3, random), 1u, null));
			}
			num4 -= catalog.GuideGauge;
		}
		List<Cn115ContentRewards.Draw> list2 = rewards.ResolveSelections(list, "arbitrator-equipment", random).Select((Cn115ContentRewards.Draw draw) =>
		{
			uint item = draw.Item.Item;
			(int, int)? tuple = pools.Growth(item, difficulty);
			if (tuple.HasValue)
			{
				(int, int) valueOrDefault3 = tuple.GetValueOrDefault();
				if (equipmentOptions.HasOptions(item))
				{
					int minimumLevel = (inventory.Rule(item) ?? throw new InvalidDataException("Missing Arbitrator equipment rule")).MinimumLevel;
					if ((minimumLevel != 105 && minimumLevel != 110) || 1 == 0)
					{
						throw new InvalidDataException("Unsupported Arbitrator growth level");
					}
					byte[] state = EquipmentOptionStateCn115.WithExperience(draw.Item.State, growth.ExperienceAtLevel(minimumLevel, random.Next(valueOrDefault3.Item1, valueOrDefault3.Item2 + 1)));
					return draw with
					{
						Item = draw.Item with
						{
							State = state
						}
					};
				}
			}
			return draw;
		}).ToList();
		Random random2 = Draw(seed, owner.Character, "material");
		long[][] array4 = pools.Materials(difficulty);
		if (array4.Length == 0 && options.UseMaterialPreviewPool)
		{
			array4 = pools.MaterialPreview(difficulty);
		}
		WisdomMaterialRule[] array5 = arbitratorRewardRates?.Materials;
		if (array5 != null)
		{
			list2.AddRange(rewards.ResolveSelections(Cn115GmDropRules.Materials(array5, random2).ToArray(), "arbitrator-material", random2));
		}
		else if (array4.Length != 0 && num2.HasValue)
		{
			decimal valueOrDefault2 = num2.GetValueOrDefault();
			if ((decimal)random2.NextInt64(100000000L) < valueOrDefault2 * 1000000m)
			{
				list2.AddRange(rewards.ResolveSelections(new _003C_003Ez__ReadOnlySingleElementList<PvfContentRewardRecipe.Selection>(new PvfContentRewardRecipe.Selection(PvfMonsterDrops.Choose(array4, random2), 1u, null)), "arbitrator-material", random2));
			}
		}
		byte rarity = checked((byte)catalog.Presentation[list2.Any((Cn115ContentRewards.Draw d) => pools.Rarities.GetValueOrDefault(d.Item.Item) == 4) ? "SR" : "R"]);
		if ((object)arbitratorRewardRates != null && savedArbitratorProgress.Gauge >= catalog.GuideGauge && num3 > 0)
		{
			rarity = arbitratorRewardRates.EnergyType;
		}
		Random random3 = Draw(seed, owner.Character, "progress");
		if (num5 >= catalog.SafetyMaximum && array.Sum() > 0m)
		{
			decimal num8 = (decimal)random3.NextInt64(100000000L) / 1000000m;
			int num9;
			if (num8 < array[0])
			{
				num9 = 2;
			}
			else
			{
				num9 = ((num8 < array[0] + array[1]) ? 3 : 4);
			}
			uint arg = SafetyRecipe(num9);
			PvfContentRewardRecipe pvfContentRewardRecipe = recipe(arg);
			if (pvfContentRewardRecipe.Groups.Length == 1)
			{
				PvfContentRewardRecipe.Group obj = pvfContentRewardRecipe.Groups[0];
				if ((object)obj != null && obj.Draws == 1)
				{
					PvfContentRewardRecipe.EquipmentContext equipment = obj.Equipment;
					if ((object)equipment != null && equipment.GrowthGroup == 22 && equipment.Rarity == 4 && equipment.GrowthColumn == 1 && equipment.EffectiveCount == num9 && equipment.EffectiveGroup == 1)
					{
						list2.AddRange(rewards.Resolve(new _003C_003Ez__ReadOnlySingleElementList<Cn115ContentRewards.Request>(new Cn115ContentRewards.Request(arg, 1u, "arbitrator-safety")), random3));
						num5 -= catalog.SafetyMaximum;
						byte b = (((object)arbitratorRewardRates != null) ? (num9 switch
						{
							2 => arbitratorRewardRates.SafetyTwoType, 
							3 => arbitratorRewardRates.SafetyThreeType, 
							_ => arbitratorRewardRates.SafetyFourType, 
						}) : checked((byte)catalog.Presentation[(num9 == 4) ? "SSSR" : "SSR"]));
						rarity = b;
						goto IL_05d0;
					}
				}
			}
			throw new InvalidDataException("Current Arbitrator safety recipe changed");
		}
		goto IL_05d0;
		IL_05d0:
		checked
		{
			if (options.UniformProgressGain)
			{
				num4 = Math.Min(catalog.MaximumGauge, num4 + decimal.ToInt32(decimal.Floor((decimal)catalog.BaseGauge * catalog.GaugeFactors[random3.Next(catalog.GaugeFactors.Length)])));
				num5 = Math.Min(catalog.SafetyMaximum, num5 + random3.Next(catalog.SafetyRange[0], catalog.SafetyRange[1] + 1));
			}
			return new ArbitratorRun.Reward(owner.Character, savedArbitratorProgress, num4, num5, rarity, list2.ToArray(), Convert.FromHexString(options.PreviewReservedHex));
		}
		uint Choose(long[][] candidates)
		{
			if ((object)gm != null)
			{
				return Cn115GmDropRules.Choose(candidates, (uint id) => pools.Rarities[id], (int r) => gm.Quality((uint)catalog.Dungeon, difficulty, r), null, random, (object)profile != null && profile.Custom);
			}
			return PvfMonsterDrops.Choose(candidates, random);
		}
	}
}
