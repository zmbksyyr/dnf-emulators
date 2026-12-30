using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfArbitratorRewards
{
	public sealed record Slot(int Icon, bool Materials, int[] Groups, int MinimumGrowth, int MaximumGrowth);

	public sealed record Table(long[][] Smart, long[][] Drops, int[] CreationRate);

	public Slot[][] Profiles { get; }

	public FrozenDictionary<int, Table> Tables { get; }

	public FrozenDictionary<uint, int> Rarities { get; }

	public PvfArbitratorRewards(PvfArbitratorCatalog rules, Func<string, IReadOnlyList<PvfToken>> read, Func<uint, PvfContentRecord?> equipment, Func<uint, PvfContentRecord?> stackable)
	{
		PvfArbitratorRewards pvfArbitratorRewards = this;
		IReadOnlyList<PvfToken> tokens = PvfSpecialFields.Blocks(read("contents/2023/arbitrator/dungeon/arbitrator.dgn"), "difficulty dropitem group list").Single();
		Profiles = PvfSpecialFields.Blocks(tokens, "group info").Select(delegate(IReadOnlyList<PvfToken> profile)
		{
			int[] array = PvfSpecialFields.Integers(profile, "item index");
			int[] ids = PvfSpecialFields.Integers(profile, "normal group index");
			int[] growth = PvfSpecialFields.Integers(profile, "fame info");
			int cursor = 0;
			if (growth.Length != array.Length * 2 || array.Length == 0)
			{
				throw Bad("profile bounds");
			}
			Slot[] result = array.Select(delegate(int icon, int index)
			{
				if (cursor >= ids.Length || ids[cursor] <= 0 || ids[cursor] > ids.Length - cursor - 1)
				{
					throw Bad("group count");
				}
				int num = ids[cursor++];
				int[] subArray = ids[cursor..(cursor + num)];
				cursor += num;
				int num2 = growth[index * 2];
				int num3 = growth[index * 2 + 1];
				JsonElement jsonElement = (stackable(checked((uint)icon)) ?? throw Bad("missing reward icon")).Sections.GetProperty("[icon]")[0];
				bool materials = jsonElement.GetArrayLength() == 2 && jsonElement[0].GetString().Equals("WorldMap/RewardButton.img", StringComparison.OrdinalIgnoreCase) && jsonElement[1].GetInt32() == 6;
				if (subArray.Any((int g) => g <= 0) || subArray.Distinct().Count() != subArray.Length || num2 < 0 || num3 < num2 || (num2 == 0 && num3 != 0))
				{
					throw Bad("group/growth bounds");
				}
				return new Slot(icon, materials, subArray, num2, num3);
			}).ToArray();
			if (cursor != ids.Length)
			{
				throw Bad("trailing groups");
			}
			return result;
		}).ToArray();
		if (rules.Difficulties.Any((int d) => d >= pvfArbitratorRewards.Profiles.Length))
		{
			throw Bad("difficulty profiles");
		}
		int[] source = Profiles.SelectMany((Slot[] p) => p).SelectMany((Slot s) => s.Groups).Distinct()
			.ToArray();
		ILookup<int, IReadOnlyList<PvfToken>> all = PvfSpecialFields.Blocks(read("etc/dungeondroptablebygroup.etc"), "table").ToLookup((IReadOnlyList<PvfToken> t) => PvfSpecialFields.Integer(t, "group"));
		Tables = ((IEnumerable<int>)source).ToFrozenDictionary((Func<int, int>)((int id) => id), (Func<int, Table>)delegate(int id)
		{
			IReadOnlyList<PvfToken>[] tables = all[id].ToArray();
			if (tables.Length == 0)
			{
				throw Bad("missing table " + id);
			}
			int[][] rates = tables.Select((IReadOnlyList<PvfToken> t) => PvfSpecialFields.Integers(t, "creation rate")).ToArray();
			if (rates.Skip(1).Any((int[] r) => !r.SequenceEqual(rates[0])))
			{
				throw Bad("creation metadata");
			}
			return new Table(Pool("smart drop item"), Pool("drop item"), rates[0]);
			long[][] Pool(string name)
			{
				int[][] candidates = (from t in tables
					select PvfSpecialFields.Integers(t, name) into r
					where r.Length != 0
					select r).ToArray();
				if (candidates.Any((int[] c) => c.Length % 2 != 0) || candidates.Skip(1).Any((int[] c) => !c.SequenceEqual(candidates[0])))
				{
					throw Bad("conflicting table " + id);
				}
				long[][] source2 = candidates.FirstOrDefault()?.Chunk(2).Select((int[] r) => new long[2]
				{
					r[0],
					r[1]
				}).ToArray() ?? Array.Empty<long[]>();
				if (source2.Any((long[] r) => r[0] <= 0 || r[1] < 0))
				{
					throw Bad("weighted candidate");
				}
				return source2.Where((long[] r) => r[1] > 0).ToArray();
			}
		}, (IEqualityComparer<int>?)null);
		Dictionary<uint, int> dictionary = new Dictionary<uint, int>();
		checked
		{
			foreach (Slot item in from s in Profiles.SelectMany((Slot[] p) => p)
				where !s.Materials
				select s)
			{
				foreach (uint item2 in (from r in item.Groups.SelectMany((int g) => pvfArbitratorRewards.Tables[g].Smart)
					select (uint)r[0]).Distinct())
				{
					PvfContentRecord pvfContentRecord = equipment(item2) ?? throw Bad("missing equipment " + item2);
					dictionary[item2] = pvfContentRecord.Sections.GetProperty("[rarity]")[0][0].GetInt32();
				}
			}
			foreach (uint item3 in (from r in (from s in Profiles.SelectMany((Slot[] p) => p)
					where s.Materials
					select s).SelectMany((Slot s) => s.Groups).Distinct().SelectMany((int g) => pvfArbitratorRewards.Tables[g].Drops.Concat(pvfArbitratorRewards.Tables[g].Smart))
				select (uint)r[0]).Distinct())
			{
				if ((object)stackable(item3) == null)
				{
					throw Bad("missing material " + item3);
				}
			}
			Rarities = dictionary.ToFrozenDictionary();
		}
	}

	public long[][] Equipment(int difficulty)
	{
		return (from r in Profiles[difficulty].Where((Slot s) => !s.Materials).SelectMany((Slot s) => s.Groups).Distinct()
				.SelectMany((int g) => Tables[g].Smart)
			select r.ToArray()).ToArray();
	}

	public long[][] Materials(int difficulty)
	{
		return (from r in Profiles[difficulty].Where((Slot s) => s.Materials).SelectMany((Slot s) => s.Groups).Distinct()
				.SelectMany((int g) => Tables[g].Drops)
			select r.ToArray()).ToArray();
	}

	public long[][] MaterialPreview(int difficulty)
	{
		return (from r in Profiles[difficulty].Where((Slot s) => s.Materials).SelectMany((Slot s) => s.Groups).Distinct()
				.SelectMany((int g) => Tables[g].Smart)
			select r.ToArray()).ToArray();
	}

	public (int Minimum, int Maximum)? Growth(uint item, int difficulty)
	{
		(int, int)[] array = (from s in Profiles[difficulty]
			where !s.Materials && s.Groups.Any((int g) => Tables[g].Smart.Any((long[] r) => r[0] == item))
			select (MinimumGrowth: s.MinimumGrowth, MaximumGrowth: s.MaximumGrowth)).Distinct().ToArray();
		if (array.Length > 1)
		{
			throw Bad("conflicting growth ranges");
		}
		if (array.Length != 0)
		{
			(int, int) tuple = array[0];
			if (tuple.Item1 != 0 || tuple.Item2 != 0)
			{
				return array[0];
			}
		}
		return null;
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Invalid Arbitrator reward catalog: " + detail);
	}
}
