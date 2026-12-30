using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115DisjointRules
{
	private readonly PvfDisjointCatalog catalog;

	private readonly HashSet<uint> excluded = new HashSet<uint>();

	private readonly HashSet<uint> noSouls = new HashSet<uint>();

	private readonly bool highGroupAt115;

	public Cn115DisjointRules(string path, bool highGroupAt115)
		: this(PvfCatalogInput.Read(path), highGroupAt115)
	{
	}

	public Cn115DisjointRules(JsonElement source, bool highGroupAt115)
	{
		this.highGroupAt115 = highGroupAt115;
		JsonElement property = source.GetProperty("scripts").GetProperty("etc/disjoint.etc").GetProperty("tokens");
		catalog = new PvfDisjointCatalog(property);
		string text = null;
		foreach (JsonElement item in property.EnumerateArray())
		{
			uint value;
			if (item[0].GetInt32() == 3)
			{
				text = item[1].GetString();
			}
			else if (item[0].GetInt32() == 0 && item[1].TryGetUInt32(out value))
			{
				if (text == "[input index]")
				{
					excluded.Add(value);
				}
				if (text == "[exclude additional result expand]")
				{
					noSouls.Add(value);
				}
			}
		}
	}

	public IReadOnlyList<(uint Item, uint Count)> Roll(PvfContentRecord source, uint sellPermille, Func<int, int>? random = null, bool registration = false, bool zeroPrice = false, bool banTradableSoul = false)
	{
		PvfEquipmentRules.Rule rule = PvfEquipmentRules.Read(source) ?? throw new InvalidDataException("Missing equipment rules");
		uint num = checked((uint)source.Id);
		int level;
		Dictionary<uint, uint> rewards;
		if ((!excluded.Contains(num) || catalog.Independent.ContainsKey(num) || (registration && catalog.Registration.ContainsKey(num))) && !rule.Type.EndsWith(" avatar]", StringComparison.Ordinal) && !(rule.Type == "[creature]") && !rule.Type.StartsWith("[artifact ", StringComparison.Ordinal) && !source.Sections.EnumerateObject().Any((JsonProperty p) => p.Name != "[except disjoint additional expand item]" && (p.Name.Contains("disjoint", StringComparison.Ordinal) || p.Name.Contains("growth", StringComparison.Ordinal) || p.Name.Contains("remodel", StringComparison.Ordinal))))
		{
			JsonElement value = source.Sections;
			if (!value.TryGetProperty("[impossible contents]", out var value2) || !value2.ToString().Contains("disjoint", StringComparison.Ordinal))
			{
				level = rule.MinimumLevel;
				PvfDisjointCatalog.LevelGroup levelGroup = ((level == 115) ? catalog.Groups[highGroupAt115 ? 1 : 0] : (catalog.Groups.SingleOrDefault((PvfDisjointCatalog.LevelGroup g) => level >= g.Lower && level < g.Upper) ?? throw new InvalidDataException("Unsupported disjoint equipment level")));
				int num2 = checked((int)PvfNpcShopCatalog.Scalar(source, "[rarity]"));
				if (num2 >= levelGroup.CubeMultipliers.Length || sellPermille > 1000)
				{
					throw new InvalidDataException("Unsupported disjoint rarity");
				}
				if (random == null)
				{
					random = RandomNumberGenerator.GetInt32;
				}
				rewards = new Dictionary<uint, uint>();
				ulong num3 = (ulong)((long)PvfNpcShopCatalog.SaleValue(source) * (long)sellPermille) / 1000uL;
				checked
				{
					if (!zeroPrice)
					{
						Add(3037u, Math.Max(1u, (uint)Math.Floor((double)num3 * levelGroup.CubeMultipliers[num2] / levelGroup.CubeDivisor)));
					}
					PvfDisjointCatalog.RewardRow rewardRow = levelGroup.Additional[num2];
					if (rewardRow.Candidates.Length != 0)
					{
						Add(rewardRow.Candidates[random(rewardRow.Candidates.Length)], LevelCount(Chance(rewardRow.Constants[2]) ? rewardRow.Constants[0] : rewardRow.Constants[1]));
					}
					PvfDisjointCatalog.RewardRow rewardRow2 = (PvfDisjointCatalog.RewardRow)((object[])(banTradableSoul ? ((object)(levelGroup.BanTradableSouls ?? throw new InvalidDataException("Missing banned-trade soul pool"))) : ((object)levelGroup.Souls)))[num2];
					if (!noSouls.Contains(num) && !source.Sections.TryGetProperty("[except disjoint additional expand item]", out value) && rewardRow2.Candidates.Length != 0 && Chance(rewardRow2.Constants[2]))
					{
						Add(rewardRow2.Candidates[random(rewardRow2.Candidates.Length)], LevelCount(rewardRow2.Constants[0]) + (Chance(rewardRow2.Constants[1]) ? 1u : 0u));
					}
					if (catalog.Independent.TryGetValue(num, out PvfDisjointCatalog.FixedReward[] value3))
					{
						PvfDisjointCatalog.FixedReward[] array = value3;
						foreach (PvfDisjointCatalog.FixedReward fixedReward in array)
						{
							Add(fixedReward.Item, fixedReward.Count);
						}
					}
					if (catalog.Events.TryGetValue(num, out PvfDisjointCatalog.FixedReward[] value4))
					{
						PvfDisjointCatalog.FixedReward[] array = value4;
						foreach (PvfDisjointCatalog.FixedReward fixedReward2 in array)
						{
							Add(fixedReward2.Item, fixedReward2.Count);
						}
					}
				}
				if (registration && catalog.Registration.TryGetValue(num, out PvfDisjointCatalog.WeightedReward[] value5))
				{
					int num5 = random(value5.Sum((PvfDisjointCatalog.WeightedReward r) => r.Weight));
					PvfDisjointCatalog.WeightedReward[] array2 = value5;
					foreach (PvfDisjointCatalog.WeightedReward weightedReward in array2)
					{
						if (num5 < weightedReward.Weight)
						{
							if (weightedReward.Item > 0)
							{
								Add((uint)weightedReward.Item, weightedReward.Count);
							}
							break;
						}
						num5 -= weightedReward.Weight;
					}
				}
				return rewards.Select((KeyValuePair<uint, uint> r) => (Key: r.Key, Value: r.Value)).ToArray();
			}
		}
		throw new InvalidDataException("Equipment requires a separate disjoint rule");
		void Add(uint item, uint amount)
		{
			rewards[item] = checked(rewards.GetValueOrDefault(item) + amount);
		}
		bool Chance(double percent)
		{
			return (double)random(1000000) < Math.Clamp(percent, 0.0, 100.0) * 10000.0;
		}
		uint LevelCount(double divisor)
		{
			double num6 = (double)Math.Max(1, level) / divisor;
			checked
			{
				uint num7 = (uint)Math.Floor(num6);
				return Math.Max(1u, num7 + (Chance((num6 - (double)num7) * 100.0) ? 1u : 0u));
			}
		}
	}
}
