using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfAvatarDisjointCatalog
{
	public const string Path = "etc/emblem/avatardisjoint_chn.etc";

	public static IReadOnlyList<int> Grades { get; } = Array.AsReadOnly(new int[5] { 2, 3, 4, 7, 8 });

	public IReadOnlyDictionary<int, int[][]> Rolls { get; }

	public IReadOnlyDictionary<int, uint[]> Pools { get; }

	public PvfAvatarDisjointCatalog(PvfGameContent content)
	{
		PvfToken[] array = content.Source.Read("etc/emblem/avatardisjoint_chn.etc").ToArray();
		if (array.Length < 8 || array[0].Text != "[avatar disjoint info]" || array[^1].Text != "[/avatar disjoint info]" || (array.Length - 2) % 6 != 0 || array[1..^1].Any((PvfToken t) => t.Kind != 0 || t.Bits < 0))
		{
			throw new InvalidDataException("Invalid CN avatar disjoint table");
		}
		Dictionary<int, List<int[]>> dictionary = new Dictionary<int, List<int[]>>();
		for (int num = 1; num < array.Length - 1; num += 6)
		{
			int bits = array[num].Bits;
			int[] array2 = array[(num + 1)..(num + 6)].Select((PvfToken t) => t.Bits).ToArray();
			if (bits <= 0 || ((IEnumerable<int>)array2).Sum((Func<int, long>)((int n) => n)) != 100)
			{
				throw new InvalidDataException("Invalid avatar disjoint grade/weights");
			}
			if (!dictionary.TryGetValue(bits, out var value))
			{
				dictionary.Add(bits, value = new List<int[]>());
			}
			value.Add(array2);
			if (value.Count > 64)
			{
				throw new InvalidDataException("Excessive avatar disjoint outputs");
			}
		}
		Rolls = dictionary.ToDictionary((KeyValuePair<int, List<int[]>> p) => p.Key, (KeyValuePair<int, List<int[]>> p) => p.Value.ToArray());
		PvfEmblemListCatalog lists = new PvfEmblemListCatalog(content.EmblemLists);
		Pools = Grades.ToDictionary((int grade) => grade, (int grade) => lists.ResolveCommon(grade).ToArray());
		foreach (uint item in Pools.Values.SelectMany((uint[] v) => v).Distinct())
		{
			PvfContentRecord pvfContentRecord = content.Items.FindStackable(item);
			if ((object)pvfContentRecord == null || PvfStackableInventoryRules.Read(pvfContentRecord).Type != "[avatar emblem]")
			{
				throw new InvalidDataException($"Missing current reward emblem {item}");
			}
		}
	}
}
