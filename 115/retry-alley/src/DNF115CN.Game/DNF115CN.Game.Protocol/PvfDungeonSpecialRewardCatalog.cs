using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfDungeonSpecialRewardCatalog
{
	public sealed record Root(uint Recipe, int Kind, int Difficulty, int Subselector, int Weight, int NativeFlag, uint Count, int? Condition);

	public sealed record Dungeon(int Id, int? Representative, IReadOnlyList<int> Aliases, int Limit, bool Enabled, IReadOnlyList<Root> Roots);

	public const string Path = "etc/dungeonspecialreward.etc";

	public IReadOnlyDictionary<int, Dungeon> Dungeons { get; }

	public PvfDungeonSpecialRewardCatalog(IReadOnlyList<PvfToken> script)
	{
		Dictionary<int, Dungeon> dictionary = new Dictionary<int, Dungeon>();
		foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(script, "dungeon special reward add").Single(), "dungeon"))
		{
			IReadOnlyList<PvfToken> tokens = item;
			int at = 0;
			int? num = null;
			if (tokens.Count > 0 && tokens[0].Text == "[representative dungeon index]")
			{
				at++;
				num = Next();
			}
			int num2 = Next();
			int num3 = Next();
			if (num2 <= 0 || num <= 0 || num3 < 0 || num3 > tokens.Count - at)
			{
				throw Bad("dungeon identity");
			}
			int[] array = (from _ in Enumerable.Range(0, num3)
				select Next()).ToArray();
			int num4 = Next();
			int num5 = Next();
			bool flag = array.Any((int a) => a <= 0) || array.Distinct().Count() != array.Length || num4 < -1;
			if (!flag)
			{
				bool flag2 = ((num5 < 0 || num5 > 1) ? true : false);
				flag = flag2;
			}
			if (flag)
			{
				throw Bad("dungeon header");
			}
			List<Root> list = new List<Root>();
			while (at < tokens.Count)
			{
				int num6 = Next();
				int num7 = Next();
				int num8 = Next();
				int num9 = 0;
				if (num8 == -1)
				{
					num8 = Next();
					num9 = Next();
				}
				int num10 = Next();
				int num11 = Next();
				int num12 = Next();
				flag = ((num7 == 1 || num7 == 1001) ? true : false);
				int? num13 = (flag ? new int?(Next()) : ((int?)null));
				flag = num6 <= 0;
				if (!flag)
				{
					bool flag3 = (((uint)num7 <= 5u || (uint)(num7 - 1000) <= 1u) ? true : false);
					flag = !flag3;
				}
				bool flag2 = flag;
				if (!flag2)
				{
					bool flag3 = ((num8 < 0 || num8 > 4) ? true : false);
					flag2 = flag3;
				}
				if (flag2 || num9 < 0 || num10 < 0 || num11 < 0 || num12 < 1 || (num7 != 5 && num12 > 1) || num13 < 0)
				{
					throw Bad("reward root");
				}
				list.Add(new Root((uint)num6, num7, num8, num9, num10, num11, (uint)num12, num13));
			}
			Dungeon value = new Dungeon(num2, num, Array.AsReadOnly(array), num4, num5 == 1, list.AsReadOnly());
			if (!dictionary.TryAdd(num2, value))
			{
				throw Bad("duplicate dungeon");
			}
			int Next()
			{
				if (at >= tokens.Count || !tokens[at].IsInteger)
				{
					throw Bad("truncated or noninteger row");
				}
				return tokens[at++].Bits;
			}
		}
		Dungeons = dictionary;
	}

	public Root RollNormal(int dungeon, int difficulty, int subselector, Random random)
	{
		Root[] array = Dungeons[dungeon].Roots.Where((Root r) => r.Kind == 0 && r.Difficulty == difficulty && r.Subselector == subselector).ToArray();
		long num = ((IEnumerable<Root>)array).Sum((Func<Root, long>)((Root r) => r.Weight));
		if (num <= 0)
		{
			throw Bad("empty normal pool");
		}
		long num2 = random.NextInt64(num);
		Root[] array2 = array;
		foreach (Root root in array2)
		{
			if (num2 < root.Weight)
			{
				return root;
			}
			num2 -= root.Weight;
		}
		throw Bad("normal pool extent");
	}

	private static InvalidDataException Bad(string field)
	{
		return new InvalidDataException("Invalid CN dungeon special reward " + field);
	}
}
