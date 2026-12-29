using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfLegacyHellRewards
{
	public const string Path = "etc/itemdropinfo_monster_hell.etc";

	private readonly long[][] equipment;

	public int[][] Rates { get; }

	public int[][] Rarity { get; }

	public int[][] Windows { get; }

	public PvfLegacyHellRewards(PvfContentSource source, long[][] equipment)
	{
		this.equipment = equipment;
		IReadOnlyList<PvfToken> tokens = source.Read("etc/itemdropinfo_monster_hell.etc");
		Rates = Rows("dungeon difficulty drop prob", 7);
		Windows = Rows("item drop ref table", 3);
		int[] array = PvfSpecialFields.Integers(tokens, "basis of rarity dicision");
		if (array.Length != 19 || array[0] != 2)
		{
			throw new InvalidDataException("Unsupported Hell rarity table");
		}
		Rarity = array.Skip(1).Chunk(9).ToArray();
		if (Rates.Length == 0 || Rates.Any((int[] r) => r[0] > r[1] || r.Any((int v) => v < 0)) || Rarity.Any((int[] r) => r.Any((int v) => v < 0) || r.Max() < 1000000) || Windows.Any((int[] r) => r[0] < 1 || r[1] < 0 || r[2] < 0) || equipment.Any((long[] r) => r.Length != 4 || r[0] <= 0 || r[3] < 0))
		{
			throw new InvalidDataException("Invalid Hell drop values");
		}
		int[][] Rows(string name, int width)
		{
			return PvfSpecialFields.Integers(tokens, name).Chunk(width).Select(delegate(int[] r)
			{
				if (r.Length != width)
				{
					throw new InvalidDataException("Incomplete Hell drop row");
				}
				return r;
			})
				.ToArray();
		}
	}

	public PvfOrdinaryRewards.Reward[] Roll(QuestAdventureProfile profile, byte mode, int count, Random random)
	{
		bool flag = (uint)(mode - 1) <= 1u;
		bool flag2 = !flag;
		if (!flag2)
		{
			bool flag3 = ((count < 0 || count > 255) ? true : false);
			flag2 = flag3;
		}
		if (flag2 || profile.Difficulty > 4)
		{
			throw new InvalidDataException("Invalid Hell reward context");
		}
		int[] array = Rates.SingleOrDefault((int[] r) => profile.BasisLevel >= r[0] && profile.BasisLevel <= r[1]) ?? throw new InvalidDataException("Missing Hell level probability");
		int[] window = Windows.SingleOrDefault((int[] r) => r[0] == profile.BasisLevel) ?? throw new InvalidDataException("Missing Hell level window");
		List<PvfOrdinaryRewards.Reward> list = new List<PvfOrdinaryRewards.Reward>();
		for (int num = 0; num < count; num++)
		{
			int num2 = array[profile.Difficulty + 2];
			if (num2 == 0 || random.Next(1001) > num2)
			{
				continue;
			}
			int roll = random.Next(1, 1000001);
			int num3 = Array.FindIndex(Rarity[mode - 1], (int v) => roll <= v);
			long[][] array2 = Pool(num3);
			if (array2.Length == 0 && num3 > 0)
			{
				array2 = Pool(0);
			}
			if (array2.Length != 0)
			{
				uint num4 = PvfMonsterDrops.Choose(array2, random);
				if (num4 != 0)
				{
					list.Add(new PvfOrdinaryRewards.Reward(num4, 1u));
				}
			}
		}
		return list.ToArray();
		long[][] Pool(int r)
		{
			return (from e in equipment
				where e[2] == r && e[1] >= Math.Max(1, profile.BasisLevel - window[1]) && e[1] <= profile.BasisLevel + window[2] && e[3] > 0
				select new long[2]
				{
					e[0],
					e[3]
				}).ToArray();
		}
	}
}
