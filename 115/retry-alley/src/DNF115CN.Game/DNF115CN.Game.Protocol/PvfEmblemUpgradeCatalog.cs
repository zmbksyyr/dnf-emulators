using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfEmblemUpgradeCatalog
{
	public sealed record Group(int Index, string[] Colors, IReadOnlyDictionary<int, uint[]> Grades);

	public sealed record Material(uint Item, uint Count);

	public sealed record Chance(int Grade, int Weight);

	public sealed record Upgrade(int Grade, Material Cost, Material? Replacement, Chance[] Results);

	public sealed record Guarantee(int Grade, int NextGrade, int[] Points);

	public sealed record Disjoint(int Rarity, uint Item, int Minimum, int Maximum);

	public const string Prefix = "live/else/chn/common/emblemremodel/symbolemblemsystem/";

	private readonly Dictionary<uint, (Group Group, int Grade)> items = new Dictionary<uint, (Group, int)>();

	public IReadOnlyList<Group> Groups { get; }

	public IReadOnlyList<Upgrade> Normal { get; }

	public IReadOnlyList<Upgrade> Special { get; }

	public IReadOnlyList<Guarantee> Guarantees { get; }

	public IReadOnlyList<Disjoint> DisjointRules { get; }

	public (Group Group, int Grade)? Find(uint item)
	{
		if (!items.TryGetValue(item, out (Group, int) value))
		{
			return null;
		}
		return value;
	}

	public PvfEmblemUpgradeCatalog(PvfContentSource source)
	{
		PvfCompiledTable table = source.ReadCompiledTable("live/else/chn/common/emblemremodel/symbolemblemsystem/emblemgroup.ctp");
		List<Group> list = new List<Group>();
		foreach (PvfCompiledRecord item in Roots(table, "[emblem group]"))
		{
			Dictionary<int, uint[]> dictionary = new Dictionary<int, uint[]>();
			foreach (PvfCompiledRecord item2 in Children(table, item, "[grade list]"))
			{
				int num = One(table, item2, "[grade]");
				uint[] array = Only(table, item2, "[list]").Cells.Select((PvfCompiledCell c) => checked((uint)Integer(c))).ToArray();
				if (num <= 0 || array.Length == 0 || array.Any((uint i) => i == 0) || !dictionary.TryAdd(num, array))
				{
					throw Bad("Invalid group grade");
				}
			}
			string[] array2 = Only(table, item, "[avatar emblem target type]").Cells.Select((PvfCompiledCell c) => c.Text ?? throw Bad("Missing color name")).ToArray();
			if (array2.Length == 0 || dictionary.Count == 0)
			{
				throw Bad("Empty group");
			}
			Group obj = new Group(item.Index, array2, dictionary);
			list.Add(obj);
			foreach (KeyValuePair<int, uint[]> item3 in dictionary)
			{
				item3.Deconstruct(out var key, out var value);
				int num2 = key;
				value = value;
				for (key = 0; key < value.Length; key++)
				{
					uint key2 = value[key];
					if (items.TryGetValue(key2, out (Group, int) value2) && (value2.Item1.Index != obj.Index || value2.Item2 != num2))
					{
						throw Bad("Ambiguous emblem group");
					}
					items[key2] = (obj, num2);
				}
			}
		}
		if (list.Count == 0)
		{
			throw Bad("Missing emblem groups");
		}
		Groups = list;
		table = source.ReadCompiledTable("live/else/chn/common/emblemremodel/symbolemblemsystem/emblemupgradesystem.ctp");
		Normal = Roots(table, "[normal upgrade]").Select(Read).ToArray();
		Special = Roots(table, "[special upgrade]").Select(Read).ToArray();
		checked
		{
			Guarantees = (from r in Roots(table, "[guarantee upgrade]")
				select new Guarantee(One(table, r, "[grade]"), One(table, r, "[next grade]"), Only(table, r, "[point]").Cells.Select((PvfCompiledCell c) => (int)Integer(c)).ToArray())).ToArray();
			if (Normal.Count == 0 || Special.Count == 0 || Guarantees.Count == 0 || Normal.Select((Upgrade r) => r.Grade).Distinct().Count() != Normal.Count || Special.Select((Upgrade r) => r.Grade).Distinct().Count() != Special.Count || Guarantees.Any((Guarantee g) => g.Points.Length != 2 || g.Points.Any((int p) => p <= 0)))
			{
				throw Bad("Missing/duplicate upgrade rules");
			}
			table = source.ReadCompiledTable("live/else/chn/common/emblemremodel/symbolemblemsystem/disjointemblem.ctp");
			DisjointRules = Roots(table, "[disjoint result info]").Select(delegate(PvfCompiledRecord r)
			{
				int[] array3 = Only(table, r, "[random value]").Cells.Select((PvfCompiledCell c) => (int)Integer(c)).ToArray();
				if (array3.Length != 2 || array3[0] < 0 || array3[1] < array3[0])
				{
					throw Bad("Invalid disjoint range");
				}
				return new Disjoint(One(table, r, "[rarity]"), (uint)One(table, r, "[item index]"), array3[0], array3[1]);
			}).ToArray();
			if (DisjointRules.Count == 0 || DisjointRules.Any((Disjoint r) => r.Item == 0) || DisjointRules.Select((Disjoint r) => r.Rarity).Distinct().Count() != DisjointRules.Count)
			{
				throw Bad("Missing/duplicate disjoint rules");
			}
		}
		Upgrade Read(PvfCompiledRecord row)
		{
			Chance[] array3 = Children(table, row, "[prob]").Select(delegate(PvfCompiledRecord r)
			{
				if (r.Cells.Length != 2)
				{
					throw Bad("Invalid probability row");
				}
				return checked(new Chance((int)Integer(r.Cells[0]), (int)Integer(r.Cells[1])));
			}).ToArray();
			if (array3.Length == 0 || array3.Any((Chance p) => p.Grade <= 0 || p.Weight < 0) || ((IEnumerable<Chance>)array3).Sum((Func<Chance, long>)((Chance p) => p.Weight)) != 10000 || array3.Select((Chance p) => p.Grade).Distinct().Count() != array3.Length)
			{
				throw Bad("Invalid probability total/grade");
			}
			PvfCompiledRecord[] array4 = Children(table, row, "[replace material]").ToArray();
			if (array4.Length > 1)
			{
				throw Bad("Duplicate replacement");
			}
			return new Upgrade(One(table, row, "[grade]"), Cost(Only(table, row, "[material]")), (array4.Length == 0) ? null : Cost(array4[0]), array3);
			static Material Cost(PvfCompiledRecord pvfCompiledRecord)
			{
				if (pvfCompiledRecord.Cells.Length == 2)
				{
					long num3 = Integer(pvfCompiledRecord.Cells[0]);
					if (num3 > 0 && num3 <= uint.MaxValue)
					{
						num3 = Integer(pvfCompiledRecord.Cells[1]);
						if (num3 > 0 && num3 <= uint.MaxValue)
						{
							return checked(new Material((uint)Integer(pvfCompiledRecord.Cells[0]), (uint)Integer(pvfCompiledRecord.Cells[1])));
						}
					}
				}
				throw Bad("Invalid material");
			}
		}
	}

	private static IEnumerable<PvfCompiledRecord> Roots(PvfCompiledTable t, string name)
	{
		return from r in t.Named(name)
			where r.Parent == -1
			select r;
	}

	private static IEnumerable<PvfCompiledRecord> Children(PvfCompiledTable t, PvfCompiledRecord r, string name)
	{
		foreach (PvfCompiledReference item in r.References.Where((PvfCompiledReference v) => v.Name == name))
		{
			ulong[] records = item.Records;
			foreach (ulong num2 in records)
			{
				PvfCompiledRecord pvfCompiledRecord = t.Records[num2];
				if (pvfCompiledRecord.Parent != r.Index || pvfCompiledRecord.Name != name)
				{
					throw Bad("Broken child ownership");
				}
				yield return pvfCompiledRecord;
			}
		}
	}

	private static PvfCompiledRecord Only(PvfCompiledTable t, PvfCompiledRecord r, string name)
	{
		PvfCompiledRecord[] array = Children(t, r, name).ToArray();
		if (array.Length != 1)
		{
			throw Bad("Missing/duplicate " + name);
		}
		return array[0];
	}

	private static int One(PvfCompiledTable t, PvfCompiledRecord r, string name)
	{
		PvfCompiledCell[] cells = Only(t, r, name).Cells;
		if (cells.Length != 1)
		{
			throw Bad("Invalid " + name);
		}
		return checked((int)Integer(cells[0]));
	}

	private static long Integer(PvfCompiledCell c)
	{
		double? number = c.Number;
		if (number.HasValue)
		{
			double valueOrDefault = number.GetValueOrDefault();
			if (valueOrDefault == Math.Truncate(valueOrDefault) && valueOrDefault >= -2147483648.0 && valueOrDefault <= 4294967295.0)
			{
				return checked((long)valueOrDefault);
			}
		}
		throw Bad("Expected exact integer");
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("CN emblem: " + reason);
	}
}
