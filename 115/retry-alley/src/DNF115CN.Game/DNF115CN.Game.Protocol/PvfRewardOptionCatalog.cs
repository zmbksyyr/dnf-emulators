using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfRewardOptionCatalog
{
	private sealed record Effective(int Weight, int[][] Main, int[] Excluded);

	public const string GrowthPath = "etc/newrandomoption/randomoptiondropvalue.etc";

	public const string EffectivePath = "etc/newrandomoption/randomoptioneffectivegroup.etc";

	private readonly Dictionary<(int Group, string Rarity, int Type), int[][]> growth = new Dictionary<(int, string, int), int[][]>();

	private readonly HashSet<(int Group, string Rarity, int Type)> conflictingGrowth = new HashSet<(int, string, int)>();

	private readonly Dictionary<(int Group, int Type), Effective[]> effective = new Dictionary<(int, int), Effective[]>();

	public IReadOnlyCollection<(int Group, string Rarity, int Type)> ConflictingGrowth => conflictingGrowth.ToArray();

	public PvfRewardOptionCatalog(Func<string, IReadOnlyList<PvfToken>> read)
	{
		string text = default(string);
		foreach (PvfSection item in from s in PvfTokens.Sections(read("etc/newrandomoption/randomoptiondropvalue.etc"), quotedLabels: false)
			where s.Name == "random option level design"
			select s)
		{
			IReadOnlyList<PvfToken> values = item.Values;
			int num;
			if (values.Count >= 5 && values[0].IsInteger)
			{
				text = values[1].Text;
				if (text != null && values[2].IsInteger)
				{
					num = ((!values[3].IsInteger) ? 1 : 0);
					goto IL_00ba;
				}
			}
			num = 1;
			goto IL_00ba;
			IL_00ba:
			bool flag = (byte)num != 0;
			if (!flag)
			{
				int bits = values[3].Bits;
				bool flag2 = ((bits < 1 || bits > 1024) ? true : false);
				flag = flag2;
			}
			if (flag)
			{
				throw new InvalidDataException("Malformed reward growth matrix header");
			}
			int num2 = values[3].Bits + 1;
			if ((values.Count - 4) % num2 != 0 || values.Skip(4).Any((PvfToken t) => !t.IsInteger || t.Bits < 0))
			{
				throw new InvalidDataException("Malformed reward growth matrix");
			}
			int[][] array = (from t in values.Skip(4)
				select t.Bits).Chunk(num2).ToArray();
			if (array.Select((int[] r) => r[0]).Distinct().Count() != array.Length)
			{
				throw new InvalidDataException("Repeated reward growth level");
			}
			(int, string, int) tuple = (values[0].Bits, text, values[2].Bits);
			if (!growth.TryAdd(tuple, array) && !growth[tuple].SelectMany((int[] r) => r).SequenceEqual(array.SelectMany((int[] r) => r)))
			{
				conflictingGrowth.Add(tuple);
			}
		}
		foreach (IReadOnlyList<PvfToken> item2 in PvfSpecialFields.Blocks(read("etc/newrandomoption/randomoptioneffectivegroup.etc"), "effective option group"))
		{
			foreach (IReadOnlyList<PvfToken> item3 in PvfSpecialFields.Blocks(item2, "effective option type group"))
			{
				Effective[] array2 = PvfSpecialFields.Blocks(item3, "option data group").Select(delegate(IReadOnlyList<PvfToken> block)
				{
					int num3 = PvfSpecialFields.Integer(block, "rate");
					int[] array3 = PvfSpecialFields.Integers(block, "main ops");
					int[] array4 = PvfSpecialFields.Integers(block, "exclude ops");
					if (num3 < 0 || array3.Length == 0 || array3.Length % 2 != 0 || array3.Chunk(2).Any(delegate(int[] r)
					{
						int num4 = r[0];
						return ((num4 <= 0 || num4 > 65535) ? true : false) || r[1] < 0;
					}) || array3.Chunk(2).Sum((Func<int[], long>)((int[] r) => r[1])) == 0L || array4.Any((int i) => (i <= 0 || i > 65535) ? true : false))
					{
						throw new InvalidDataException("Invalid effective option pool");
					}
					return new Effective(num3, array3.Chunk(2).ToArray(), array4);
				}).ToArray();
				if (array2.Length == 0 || ((IEnumerable<Effective>)array2).Sum((Func<Effective, long>)((Effective r) => r.Weight)) <= 0 || !effective.TryAdd((Index(item2), Index(item3)), array2))
				{
					throw new InvalidDataException("Empty or repeated effective option group");
				}
				static int Index(IReadOnlyList<PvfToken> block)
				{
					if (block.Count <= 0 || !block[0].IsInteger || block[0].Bits < 0)
					{
						throw new InvalidDataException("Missing effective option group index");
					}
					return block[0].Bits;
				}
			}
		}
		if (growth.Count == 0 || effective.Count == 0)
		{
			throw new InvalidDataException("Missing reward option rules");
		}
	}

	public int RollLevel(PvfContentRewardRecipe.EquipmentContext context, Random random, int growthType = 0)
	{
		string item = context.Rarity switch
		{
			2 => "rare", 
			3 => "unique", 
			4 => "epic", 
			5 => "chronicle", 
			6 => "legendary", 
			_ => throw new InvalidDataException("Unmapped reward growth rarity"), 
		};
		(int, string, int) tuple = (context.GrowthGroup, item, growthType);
		if (conflictingGrowth.Contains(tuple))
		{
			(int, string, int) tuple2 = tuple;
			throw new InvalidDataException("Conflicting reward growth matrix: " + tuple2.ToString());
		}
		if (!growth.TryGetValue(tuple, out int[][] value) || context.GrowthColumn < 0 || value.Any((int[] r) => context.GrowthColumn >= r.Length - 1))
		{
			throw new InvalidDataException("Missing reward growth column");
		}
		return Weighted(value.Select((int[] r) => new int[2]
		{
			r[0],
			r[context.GrowthColumn + 1]
		}).ToArray(), random);
	}

	public byte[] Create(uint item, byte[] core, int equipmentLevel, PvfContentRewardRecipe.EquipmentContext context, PvfEquipmentOptions options, PvfOptionSystemsCatalog levels, Random random)
	{
		if (core.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(2)) != item)
		{
			throw new InvalidDataException("Reward equipment identity mismatch");
		}
		PvfEquipmentOptions.CreationSlot[] array = options.CreationSlots(item);
		byte[] array2 = core.ToArray();
		Dictionary<int, Effective> dictionary = new Dictionary<int, Effective>();
		HashSet<int> used = array.Where((PvfEquipmentOptions.CreationSlot d) => d.Group <= 0).Select((Func<PvfEquipmentOptions.CreationSlot, int>)((PvfEquipmentOptions.CreationSlot d) => d.Fixed)).ToHashSet();
		if (used.Count != array.Count((PvfEquipmentOptions.CreationSlot d) => d.Group <= 0))
		{
			throw new InvalidDataException("Duplicate fixed reward options");
		}
		PvfEquipmentOptions.CreationSlot[] array3 = array;
		foreach (PvfEquipmentOptions.CreationSlot slot in array3)
		{
			int num2 = slot.Fixed;
			if (slot.Group > 0)
			{
				int[][] array4 = slot.Choices;
				if (context.EffectiveCount > 0)
				{
					if (!dictionary.TryGetValue(slot.Group, out var group))
					{
						if (!effective.TryGetValue((context.EffectiveGroup, slot.Group), out Effective[] value))
						{
							throw new InvalidDataException("Missing effective reward option group");
						}
						int num3 = Weighted(value.Select((Effective c, int i) => new int[2] { i, c.Weight }).ToArray(), random);
						dictionary.Add(slot.Group, group = value[num3]);
					}
					array4 = ((IEnumerable<int[]>)((slot.Position <= context.EffectiveCount) ? ((Array)group.Main) : ((Array)array4))).Where((int[] r) => !group.Excluded.Contains(r[0]) && slot.Choices.Any((int[] c) => c[0] == r[0] && c[1] > 0)).ToArray();
				}
				num2 = Weighted(array4.Where((int[] r) => !used.Contains(r[0])).ToArray(), random);
				if (!used.Add(num2))
				{
					throw new InvalidDataException("Duplicate generated reward option");
				}
			}
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(154 + (slot.Position - 1) * 2), checked((ushort)num2));
		}
		bool flag = array.Length != 0;
		if (flag)
		{
			bool flag2 = ((equipmentLevel == 105 || equipmentLevel == 110) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			array2 = EquipmentOptionStateCn115.WithExperience(array2, levels.ExperienceAtLevel(equipmentLevel, RollLevel(context, random)));
		}
		return array2;
	}

	private static int Weighted(int[][] rows, Random random)
	{
		if (rows.Length == 0 || rows.Any((int[] r) => r.Length != 2 || r[1] < 0) || ((IEnumerable<int[]>)rows).Sum((Func<int[], long>)((int[] r) => r[1])) <= 0)
		{
			throw new InvalidDataException("Empty reward option distribution");
		}
		long ticket = random.NextInt64(((IEnumerable<int[]>)rows).Sum((Func<int[], long>)((int[] r) => r[1])));
		return rows.First((int[] r) => (ticket -= r[1]) < 0)[0];
	}
}
