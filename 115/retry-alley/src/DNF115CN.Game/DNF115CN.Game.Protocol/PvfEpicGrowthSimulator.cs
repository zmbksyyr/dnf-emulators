using System;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed record PvfEpicGrowthSimulator(string Edition, string MailTitle, int MinimumClearSeconds, PvfEpicGrowthSimulator.Buff FatigueBuff, int AllBuffSeconds, int RestrictLevel, int Extractions, int TotalBookMission, PvfEpicGrowthSimulator.BookReward[] BookRewards, PvfEpicGrowthSimulator.ShopRow[] Shop, int[] OathBoxItems, int[] Grades, PvfEpicGrowthSimulator.Item[] Items, PvfEpicGrowthSimulator.Difficulty[] Difficulties, int[] DropItems, PvfEpicGrowthSimulator.Oath[] Oaths, int OathMissionExp, PvfEpicGrowthSimulator.SynthesisRate[] SynthesisRates, PvfEpicGrowthSimulator.SynthesisCost[] SynthesisCosts, PvfEpicGrowthSimulator.Weighted[] DisjointValues, int[] SynthesisItems, PvfEpicGrowthSimulator.Box TreasureBox, PvfEpicGrowthSimulator.Mission[] Missions)
{
	public sealed record Buff(int Seconds, int Rate);

	public sealed record BookReward(int Set, int Tier, int Grade, uint Item, uint Count);

	public sealed record ShopRow(int Type, int Currency, int Price, int Limit, int Period, uint Display);

	public sealed record Item(int Index, uint Real, int Set, int Points, int Rarity, bool Stone);

	public sealed record Weighted(int Key, int Weight, int Count = 1);

	public sealed record Difficulty(int Level, int SetPoint, int ClearExp, Weighted[] Drops, Weighted[] Rarities, Weighted[] SetWeights);

	public sealed record Oath(int Level, int Exp, int Points);

	public sealed record SynthesisRate(int Material, int Count, int Result, int Weight);

	public sealed record SynthesisCost(int Rarity, int Count, int Seals);

	public sealed record Box(int MaximumCount, int EpicBase, int EpicBonus, int PrimevalBase, int PrimevalBonus, Weighted? Bonus, Weighted[] EpicRewards, Weighted[] PrimevalRewards);

	public sealed record Mission(int Id, bool Daily, bool Hidden, string Kind, int Value, string Reward, int Count, uint Item, int Param, int[] Select);

	public const int Event = 2662;

	public const int Sets = 12;

	public const int Slots = 11;

	public const int Rare = 2;

	public const int Unique = 3;

	public const int Legendary = 6;

	public const int Epic = 4;

	public const int Primeval = 8;

	public const int GenericStone = 1;

	public Item? Find(int index)
	{
		return Items.FirstOrDefault((Item i) => i.Index == index);
	}

	public ShopRow? ShopFor(int type)
	{
		return Shop.FirstOrDefault((ShopRow s) => s.Type == type);
	}

	public Mission? MissionFor(int id)
	{
		return Missions.FirstOrDefault((Mission m) => m.Id == id);
	}

	public static int Rank(int rarity)
	{
		return rarity switch
		{
			2 => 0, 
			3 => 1, 
			6 => 2, 
			4 => 3, 
			8 => 4, 
			_ => -1, 
		};
	}

	public Item? Stone(int set, int rarity)
	{
		return Items.FirstOrDefault((Item i) => i.Stone && i.Set == set && i.Rarity == rarity && DropItems.Contains(i.Index));
	}

	public int OathPoints(int level)
	{
		return Oaths.FirstOrDefault((Oath o) => o.Level == level)?.Points ?? 0;
	}

	public int GradeGroup(int points)
	{
		int result = -1;
		for (int i = 0; i < Grades.Length; i += 2)
		{
			if (points >= Grades[i + 1])
			{
				result = Grades[i];
			}
		}
		return result;
	}

	public Difficulty DifficultyFor(int points)
	{
		return Difficulties.Where((Difficulty d) => d.SetPoint <= points).MaxBy((Difficulty d) => d.SetPoint) ?? Difficulties[0];
	}
}
