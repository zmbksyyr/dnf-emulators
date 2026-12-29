using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfNoblesseDuskCatalog
{
	public sealed record Attribute(int Id, string Name, int Kind, int[] Values);

	public sealed record Fixed(PvfSeonDungeon.Cell Cell, int Attribute);

	public sealed record Buff(int Id, string Effect, int Value);

	public const string Path = "contents/2023/noblessecodesemiraid/etc/noblessecodesemiraid.cos";

	public const string ClientPath = "contents/2023/noblessecodesemiraid/etc/noblessecodesemiraid_clientonly.cos";

	public PvfSeonDungeon Common { get; }

	public IReadOnlyDictionary<int, Attribute> Attributes { get; }

	public IReadOnlyList<Fixed> FixedGrids { get; }

	public IReadOnlyList<PvfSeonDungeon.Cell> BuffCells { get; }

	public IReadOnlyList<PvfSeonDungeon.Cell> BonusCells { get; }

	public IReadOnlyList<PvfSeonDungeon.Cell> EmptyCells { get; }

	public int BuffCount { get; }

	public int BonusCount { get; }

	public int StartAttribute { get; }

	public uint BossMonster { get; }

	public IReadOnlyDictionary<int, Buff> Buffs { get; }

	public string Fingerprint { get; }

	public IReadOnlyList<Attribute> BonusAttributes => Attributes.Values.Where(delegate(Attribute a)
	{
		bool flag = a.Kind == 1;
		if (flag)
		{
			string name = a.Name;
			bool flag2 = ((name == "Start" || name == "Boss") ? true : false);
			flag = !flag2;
		}
		return flag && !FixedGrids.Any((Fixed f) => f.Attribute == a.Id);
	}).ToArray();

	public PvfNoblesseDuskCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve, PvfHigherDungeonAdmission admission)
	{
		PvfNoblesseDuskCatalog pvfNoblesseDuskCatalog = this;
		Common = new PvfSeonDungeon("contents/2023/noblessecodesemiraid/etc/noblessecodesemiraid.cos", "noblesse code semiraid", "NOBLESSE CODE SEMIRAID", read, resolve, admission, "contents/2023/noblessecodesemiraid/etc/noblessecodesemiraid_clientonly.cos");
		IReadOnlyList<PvfToken> main = Common.Main;
		IReadOnlyList<PvfToken> tokens = Common.Read("contents/2023/noblessecodesemiraid/etc/noblessecodesemiraid_clientonly.cos");
		Dictionary<int, Attribute> attributes = new Dictionary<int, Attribute>();
		string text = default(string);
		foreach (PvfToken[] item in PvfSpecialFields.Field(main, "attribute list").Chunk(6))
		{
			int num;
			if (item.Length == 6 && item[0].IsInteger)
			{
				text = item[1].Text;
				if (text != null && text.Length > 0 && !item.Skip(2).Any((PvfToken t) => !t.IsInteger))
				{
					num = ((item[0].Bits <= 0) ? 1 : 0);
					goto IL_00f8;
				}
			}
			num = 1;
			goto IL_00f8;
			IL_00f8:
			bool flag = (byte)num != 0;
			if (!flag)
			{
				int bits = item[2].Bits;
				bool flag2 = ((bits < 0 || bits > 1) ? true : false);
				flag = flag2;
			}
			if (flag || item.Skip(3).Any((PvfToken t) => t.Bits < 0) || !attributes.TryAdd(item[0].Bits, new Attribute(item[0].Bits, text, item[2].Bits, (from t in item.Skip(3)
				select t.Bits).ToArray())))
			{
				throw Bad("attribute");
			}
		}
		Attributes = attributes;
		StartAttribute = Point("Start", Common.Start).Id;
		Point("Boss", Common.Boss);
		FixedGrids = (from r in Rows("fixed grid", 3)
			select new Fixed(new PvfSeonDungeon.Cell(r[0], r[1]), r[2])).ToArray();
		BuffCells = (from r in Rows("buff random grid", 2)
			select new PvfSeonDungeon.Cell(r[0], r[1])).ToArray();
		BonusCells = (from r in Rows("bonus random grid", 2)
			select new PvfSeonDungeon.Cell(r[0], r[1])).ToArray();
		int[] array = PvfSpecialFields.Integers(tokens, "empty grid");
		if (array.Length % 2 != 0)
		{
			throw Bad("empty grid");
		}
		EmptyCells = (from r in array.Chunk(2)
			select new PvfSeonDungeon.Cell(r[0], r[1])).ToArray();
		BuffCount = Common.Number("buff grid count");
		BonusCount = Common.Number("bonus grid count");
		PvfSeonDungeon.Cell[] cells = FixedGrids.Select((Fixed f) => f.Cell).Concat(BuffCells).Concat(BonusCells)
			.Append(Common.Start)
			.Append(Common.Boss)
			.ToArray();
		if (!cells.Concat(EmptyCells).ToHashSet().SetEquals(Common.Maps.Select((PvfSeonDungeon.Map m) => m.Cell)) || cells.Distinct().Count() != cells.Length || EmptyCells.Any((PvfSeonDungeon.Cell c) => c != pvfNoblesseDuskCatalog.Common.Start && cells.Contains(c)) || cells.Length - 1 > 16 || BuffCount > BuffCells.Count || BonusCount > BonusCells.Count || FixedGrids.Any((Fixed f) => !attributes.TryGetValue(f.Attribute, out Attribute value) || value.Kind != 1 || value.Id == pvfNoblesseDuskCatalog.StartAttribute || value.Name == "Boss"))
		{
			throw Bad("board coverage");
		}
		BossMonster = checked((uint)PvfSpecialFields.Integer(tokens, "last boss index"));
		int[] array2 = PvfSpecialFields.Integers(tokens, "last boss grid");
		if (BossMonster == 0 || array2.Length != 2 || new PvfSeonDungeon.Cell(array2[0], array2[1]) != Common.Boss)
		{
			throw Bad("boss");
		}
		Dictionary<int, Buff> buffs = new Dictionary<int, Buff>();
		foreach (PvfToken[] item2 in PvfSpecialFields.Field(tokens, "buff info").Chunk(5))
		{
			if (item2.Length == 5 && item2[0].IsInteger)
			{
				string text2 = item2[1].Text;
				if (text2 != null && text2.Length > 0 && item2[2].IsInteger && item2[3].Text != null && item2[4].Text != null && item2[0].Bits > 0 && item2[2].Bits >= 0 && buffs.TryAdd(item2[0].Bits, new Buff(item2[0].Bits, text2, item2[2].Bits)))
				{
					continue;
				}
			}
			throw Bad("buff");
		}
		Buffs = buffs;
		if (attributes.Values.Where((Attribute a) => a.Kind == 0).Any((Attribute a) => a.Values.Any((int v) => v > 0 && !buffs.ContainsKey(v))))
		{
			throw Bad("buff link");
		}
		Fingerprint = Common.Fingerprint();
		Attribute Point(string name, PvfSeonDungeon.Cell cell)
		{
			Attribute attribute = attributes.Values.SingleOrDefault((Attribute a) => a.Name == name);
			if ((object)attribute == null || attribute.Kind != 1 || attribute.Values[0] != cell.X || attribute.Values[1] != cell.Y)
			{
				throw Bad(name);
			}
			return attribute;
		}
		int[][] Rows(string name, int width)
		{
			int[] array3 = PvfSpecialFields.Integers(main, name);
			if (array3.Length == 0 || array3.Length % width != 0)
			{
				throw Bad(name);
			}
			return array3.Chunk(width).ToArray();
		}
	}

	private static InvalidDataException Bad(string field)
	{
		return new InvalidDataException("Invalid Noblesse Dusk: " + field);
	}
}
