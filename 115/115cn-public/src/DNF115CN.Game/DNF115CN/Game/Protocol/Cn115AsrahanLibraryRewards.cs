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

public sealed class Cn115AsrahanLibraryRewards(PvfAsrahanLibraryCatalog rules, PvfAsrahanLibraryRewards pools, Cn115ContentRewards rewards, SqliteAsrahanLibraryProgressStore progress, Cn115AsrahanLibraryOptions options, Cn115Inventory inventory, PvfEquipmentOptions equipmentOptions, PvfOptionSystemsCatalog growth)
{
	public Cn115GmDropRules? GmDrops { get; set; }

	private static Random Draw(uint seed, long actor, string scope)
	{
		return new Random(BinaryPrimitives.ReadInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"{seed}:asrahan-library:{actor}:{scope}"))));
	}

	public AsrahanLibraryRun.Reward Prepare(SpecialDungeonOwner owner, byte difficulty, uint seed)
	{
		options.Validate();
		if (difficulty != rules.Difficulty)
		{
			throw new InvalidDataException("Unsupported Library difficulty");
		}
		SavedAsrahanLibraryProgress savedAsrahanLibraryProgress = progress.Read(owner) ?? throw new InvalidDataException("Missing Library progress owner");
		Random random = Draw(seed, owner.Character, "equipment");
		DungeonDropProfile dungeonDropProfile = (GmDrops?.Snapshot)?.Profile((uint)rules.Dungeon, difficulty);
		DungeonDropProfile custom = (((object)dungeonDropProfile != null && dungeonDropProfile.Custom) ? dungeonDropProfile : null);
		List<Cn115ContentRewards.Draw> items = new List<Cn115ContentRewards.Draw>();
		decimal num = options.EpicPercent + options.FusionPercent + options.PrimevalPercent;
		decimal num2 = (decimal)random.NextInt64(100000000L) / 1000000m;
		bool flag = (object)custom == null || Cn115GmDropRules.Wins(custom.Ground.Equipment ?? num, random);
		if ((object)custom != null)
		{
			num2 = num2 * num / 100m;
		}
		if (flag && num2 < options.EpicPercent)
		{
			Add(pools.NormalEpics, "library-epic", random, grow: true, natural: true);
		}
		else if (flag && num2 < options.EpicPercent + options.FusionPercent)
		{
			Add(pools.Fusion(), "library-fusion", random, grow: false, natural: true);
		}
		else if (flag && num2 < num)
		{
			Add(pools.Fusion(8), "library-primeval", random, grow: false, natural: true);
		}
		Random random2 = Draw(seed, owner.Character, "material");
		decimal? num3 = custom?.Ground.Material;
		if (num3.HasValue)
		{
			decimal valueOrDefault = num3.GetValueOrDefault();
			if (!Cn115GmDropRules.Wins(valueOrDefault, random2))
			{
				goto IL_02e0;
			}
		}
		WisdomMaterialRule[] array = custom?.SpecialGroundMaterials;
		if (array != null)
		{
			items.AddRange(rewards.ResolveSelections(Cn115GmDropRules.Materials(array, random2).ToArray(), "library-material", random2));
		}
		else if ((decimal)random2.NextInt64(100000000L) < options.MaterialPercent * 1000000m)
		{
			Add(pools.Materials, "library-material", random2);
		}
		goto IL_02e0;
		IL_02e0:
		Random random3 = Draw(seed, owner.Character, "records");
		int recordGain = (options.UniformRecordsGain ? decimal.ToInt32(decimal.Floor((decimal)rules.BaseGauge * rules.GaugeFactors[random3.Next(rules.GaugeFactors.Length)])) : 0);
		AsrahanLibraryProgress.Clear clear = AsrahanLibraryProgress.Advance(rules, new AsrahanLibraryProgress.State(savedAsrahanLibraryProgress.Records, savedAsrahanLibraryProgress.Primeval), recordGain, options.RecordsEpicFusion ? rules.GuideGauge : 0);
		if (clear.RecordsDue)
		{
			if (!options.RecordsEpicFusion)
			{
				throw new InvalidDataException("Library records exchange is not configured");
			}
			Add(pools.Fusion(4), "library-records", random3);
		}
		if (clear.PrimevalDue)
		{
			Add(pools.Fusion(8), "library-guarantee", Draw(seed, owner.Character, "guarantee"));
		}
		string key;
		if (items.Any((Cn115ContentRewards.Draw i) => pools.Rarities.GetValueOrDefault(i.Item.Item) == 8))
		{
			key = "DROP_SSSR";
		}
		else if (items.Any((Cn115ContentRewards.Draw i) =>
		{
			string kind = i.Kind;
			return (kind == "library-fusion" || kind == "library-records") ? true : false;
		}))
		{
			key = "DROP_SSR";
		}
		else
		{
			key = (items.Any((Cn115ContentRewards.Draw i) => pools.Rarities.GetValueOrDefault(i.Item.Item) == 4) ? "DROP_SR" : "DROP_R");
		}
		return new AsrahanLibraryRun.Reward(owner.Character, savedAsrahanLibraryProgress, clear.After.Records, clear.After.Primeval, checked((byte)rules.Presentation[key]), items.ToArray(), Convert.FromHexString(options.PreviewReservedHex));
		void Add(PvfBoosterTable.Candidate[] candidates, string kind, Random rng, bool grow = false, bool natural = false)
		{
			if (candidates.Length == 0)
			{
				throw new InvalidDataException("Missing current Library pool: " + kind);
			}
			if (natural && (object)custom != null)
			{
				uint chosen = Cn115GmDropRules.Choose(candidates.Select((PvfBoosterTable.Candidate c) => new long[2] { c.Item, c.Weight }).ToArray(), (uint id) => pools.Rarities.GetValueOrDefault(id, -1), (int r) => custom.Ground.Quality(r), custom.GroundEquipmentItems, rng);
				if (chosen == 0)
				{
					return;
				}
				candidates = candidates.Where((PvfBoosterTable.Candidate c) => c.Item == chosen).ToArray();
			}
			PvfBoosterTable.Candidate candidate = PvfBoosterTable.Pick(new PvfBoosterTable.Group(1, candidates), rng.Next(candidates.Sum((PvfBoosterTable.Candidate c) => c.Weight)));
			List<PvfContentRewardRecipe.Selection> list = new List<PvfContentRewardRecipe.Selection>();
			if (pools.Bundles.TryGetValue(candidate.Item, out PvfBoosterTable.Group[] value))
			{
				PvfBoosterTable.Group[] array2 = value;
				foreach (PvfBoosterTable.Group obj in array2)
				{
					for (uint num5 = 0u; num5 < candidate.Quantity; num5++)
					{
						for (int num6 = 0; num6 < obj.Draws; num6++)
						{
							PvfBoosterTable.Candidate candidate2 = PvfBoosterTable.Pick(obj, rng.Next(obj.Candidates.Sum((PvfBoosterTable.Candidate c) => c.Weight)));
							list.Add(new PvfContentRewardRecipe.Selection(candidate2.Item, candidate2.Quantity, null));
						}
					}
				}
			}
			else
			{
				list.Add(new PvfContentRewardRecipe.Selection(candidate.Item, candidate.Quantity, null));
			}
			Cn115ContentRewards.Draw[] array3 = rewards.ResolveSelections(list, kind, rng);
			for (int num4 = 0; num4 < array3.Length; num4++)
			{
				Cn115ContentRewards.Draw draw = array3[num4];
				if (grow)
				{
					PvfAsrahanLibraryRewards.Slot slot = pools.Growth(draw.Item.Item);
					if ((object)slot != null && equipmentOptions.HasOptions(draw.Item.Item))
					{
						int minimumLevel = (inventory.Rule(draw.Item.Item) ?? throw new InvalidDataException("Missing Library growth rule")).MinimumLevel;
						if ((minimumLevel != 105 && minimumLevel != 110) || 1 == 0)
						{
							throw new InvalidDataException("Unsupported Library growth level");
						}
						draw = draw with
						{
							Item = draw.Item with
							{
								State = EquipmentOptionStateCn115.WithExperience(draw.Item.State, growth.ExperienceAtLevel(minimumLevel, rng.Next(slot.MinimumGrowth, slot.MaximumGrowth + 1)))
							}
						};
					}
				}
				items.Add(draw);
			}
		}
	}
}
