using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfAsrahanLibraryRewards
{
	public sealed record Slot(int Icon, int[] Groups, int MinimumGrowth, int MaximumGrowth);

	public sealed record Bonus(string Name, int NativeKind, int Icon, int[] Groups);

	public sealed record Profile(Slot[] Normal, Bonus[] FusionSlots);

	public sealed record Table(PvfBoosterTable.Candidate[] Smart, PvfBoosterTable.Candidate[] Items, int[] CreationRate);

	public Profile[] Profiles { get; }

	public FrozenDictionary<int, Table> Tables { get; }

	public FrozenDictionary<uint, int> Rarities { get; }

	public FrozenDictionary<uint, PvfBoosterTable.Group[]> Bundles { get; }

	public PvfBoosterTable.Candidate[] NormalEpics => (from c in Pool(Profiles[0].Normal.SelectMany((Slot s) => s.Groups))
		where Rarities.GetValueOrDefault(c.Item) == 4
		select c).ToArray();

	public PvfBoosterTable.Candidate[] Materials => (from c in Pool(Profiles[0].Normal.SelectMany((Slot s) => s.Groups))
		where !Rarities.ContainsKey(c.Item)
		select c).ToArray();

	public PvfBoosterTable.Candidate[] Fusion(int? rarity = null)
	{
		return Pool(Profiles[0].FusionSlots.SelectMany((Bonus s) => s.Groups)).Where(delegate(PvfBoosterTable.Candidate c)
		{
			if (!rarity.HasValue)
			{
				return Rarities.GetValueOrDefault(c.Item) != 8;
			}
			int valueOrDefault = rarity.GetValueOrDefault();
			return Rarities.GetValueOrDefault(c.Item) == valueOrDefault;
		}).ToArray();
	}

	public Slot? Growth(uint item)
	{
		return Profiles[0].Normal.SingleOrDefault((Slot s) => s.MinimumGrowth > 0 && Pool(s.Groups).Any((PvfBoosterTable.Candidate c) => c.Item == item));
	}

	private PvfBoosterTable.Candidate[] Pool(IEnumerable<int> groups)
	{
		return groups.Distinct().SelectMany(delegate(int id)
		{
			Table table = Tables[id];
			return (table.Smart.Length == 0) ? table.Items : table.Smart;
		}).ToArray();
	}

	public PvfAsrahanLibraryRewards(Func<string, IReadOnlyList<PvfToken>> read, Func<uint, PvfContentRecord?> equipment, Func<uint, PvfContentRecord?> stackable, string dungeonPath = "contents/2024/asrahanlibrary/dungeon/100004006_asrahanlibrary.dgn")
	{
		IEnumerable<IReadOnlyList<PvfToken>> source = PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(read(dungeonPath), "difficulty dropitem group list").Single(), "group info");
		Profiles = source.Select(delegate(IReadOnlyList<PvfToken> profile)
		{
			int[] array = PvfSpecialFields.Integers(profile, "item index");
			int[] groups = PvfSpecialFields.Integers(profile, "normal group index");
			int[] growth = PvfSpecialFields.Integers(profile, "fame info");
			int cursor = 0;
			if (array.Length == 0 || growth.Length != array.Length * 2)
			{
				throw Bad("profile");
			}
			Slot[] normal = array.Select(delegate(int icon, int index)
			{
				int[] groups2 = NextGroups(groups, ref cursor);
				int num = growth[2 * index];
				int num2 = growth[2 * index + 1];
				if (icon <= 0 || (object)stackable(checked((uint)icon)) == null || num < 0 || num2 < num || (num == 0 && num2 != 0))
				{
					throw Bad("normal slot");
				}
				return new Slot(icon, groups2, num, num2);
			}).ToArray();
			if (cursor != groups.Length)
			{
				throw Bad("trailing groups");
			}
			Bonus[] array2 = (from s in PvfTokens.Sections(profile, quotedLabels: false)
				where s.Name == "special custom reward info"
				select s).Select(delegate(PvfSection s)
			{
				IReadOnlyList<PvfToken> values = s.Values;
				if (values.Count >= 5)
				{
					string text = values[0].Text;
					if (text != null && !values.Skip(1).Any((PvfToken t) => !t.IsInteger))
					{
						int cursor2 = 3;
						int[] groups2 = NextGroups(values.Select((PvfToken t) => t.Bits).ToArray(), ref cursor2);
						if (cursor2 != values.Count || values[1].Bits < 0 || values[2].Bits <= 0 || (object)stackable(checked((uint)values[2].Bits)) == null)
						{
							throw Bad("bonus bounds");
						}
						return new Bonus(text, values[1].Bits, values[2].Bits, groups2);
					}
				}
				throw Bad("bonus header");
			}).ToArray();
			if (array2.Length == 0 || array2.Select((Bonus s) => s.Name).Distinct().Count() != array2.Length)
			{
				throw Bad("bonus identities");
			}
			return new Profile(normal, array2);
		}).ToArray();
		if (Profiles.Length == 0)
		{
			throw Bad("profiles");
		}
		int[] source2 = Profiles.SelectMany((Profile p) => p.Normal.SelectMany((Slot s) => s.Groups).Concat(p.FusionSlots.SelectMany((Bonus s) => s.Groups))).Distinct().ToArray();
		ILookup<int, IReadOnlyList<PvfToken>> all = PvfSpecialFields.Blocks(read("etc/dungeondroptablebygroup.etc"), "table").ToLookup((IReadOnlyList<PvfToken> t) => PvfSpecialFields.Integer(t, "group"));
		Tables = ((IEnumerable<int>)source2).ToFrozenDictionary((Func<int, int>)((int id) => id), (Func<int, Table>)delegate(int id)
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
			PvfBoosterTable.Candidate[] Pool(string name)
			{
				int[][] rows = (from t in tables
					select PvfSpecialFields.Integers(t, name) into r
					where r.Length != 0
					select r).ToArray();
				if (rows.Any((int[] r) => r.Length % 2 != 0) || rows.Skip(1).Any((int[] r) => !r.SequenceEqual(rows[0])))
				{
					throw Bad("conflicting pool " + id);
				}
				return (from r in (rows.FirstOrDefault() ?? Array.Empty<int>()).Chunk(2).Select(delegate(int[] r)
					{
						if (r[0] <= 0 || r[1] < 0)
						{
							throw Bad("candidate");
						}
						return new PvfBoosterTable.Candidate(checked((uint)r[0]), r[1], 1u);
					})
					where r.Weight > 0
					select r).ToArray();
			}
		}, (IEqualityComparer<int>?)null);
		Dictionary<uint, int> dictionary = new Dictionary<uint, int>();
		Dictionary<uint, PvfBoosterTable.Group[]> dictionary2 = new Dictionary<uint, PvfBoosterTable.Group[]>();
		foreach (uint item in (from c in Tables.Values.SelectMany((Table t) => t.Smart.Concat(t.Items))
			select c.Item).Distinct())
		{
			PvfContentRecord pvfContentRecord = equipment(item);
			if ((object)pvfContentRecord != null)
			{
				dictionary[item] = pvfContentRecord.Sections.GetProperty("[rarity]")[0][0].GetInt32();
				continue;
			}
			PvfContentRecord pvfContentRecord2 = stackable(item);
			if ((object)pvfContentRecord2 != null)
			{
				string type = PvfStackableInventoryRules.Read(pvfContentRecord2).Type;
				if ((type == "[booster]" || type == "[booster random]") ? true : false)
				{
					dictionary2[item] = PvfBoosterTable.Read(pvfContentRecord2);
				}
				continue;
			}
			throw Bad("missing item " + item);
		}
		foreach (PvfBoosterTable.Candidate item2 in dictionary2.Values.SelectMany((PvfBoosterTable.Group[] v) => v).SelectMany((PvfBoosterTable.Group v) => v.Candidates))
		{
			if ((object)equipment(item2.Item) == null && (object)stackable(item2.Item) == null)
			{
				throw Bad("missing bundle item " + item2.Item);
			}
		}
		Rarities = dictionary.ToFrozenDictionary();
		Bundles = dictionary2.ToFrozenDictionary();
	}

	private static int[] NextGroups(int[] values, ref int cursor)
	{
		if (cursor >= values.Length || values[cursor] <= 0 || values[cursor] > values.Length - cursor - 1)
		{
			throw Bad("group count");
		}
		int num = values[cursor++];
		int[] subArray = values[cursor..(cursor + num)];
		cursor += num;
		if (subArray.Any((int v) => v <= 0) || subArray.Distinct().Count() != subArray.Length)
		{
			throw Bad("group identity");
		}
		return subArray;
	}

	private static InvalidDataException Bad(string value)
	{
		return new InvalidDataException("Invalid Library reward " + value);
	}
}
