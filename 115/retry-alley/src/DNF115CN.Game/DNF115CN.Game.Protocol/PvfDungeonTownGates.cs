using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfDungeonTownGates
{
	public sealed record Gate(int Town, int Area, int World, int MinimumLevel, int[] RequiredQuests, int[] ExcludedQuests);

	public IReadOnlyList<Gate> Gates { get; }

	public PvfDungeonTownGates(IReadOnlyDictionary<int, string> towns, Func<string, IReadOnlyList<PvfToken>> read, int? world = null)
	{
		List<Gate> list = new List<Gate>();
		foreach (var (town, arg) in towns)
		{
			foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(read(arg), "area"))
			{
				int num2 = item.ToList().FindIndex((PvfToken t) => t.Label == "dungeon gate");
				if (num2 >= 0)
				{
					if (item.Count == 0 || !item[0].IsInteger || num2 + 1 >= item.Count || !item[num2 + 1].IsInteger)
					{
						throw new InvalidDataException("Invalid town dungeon gate");
					}
					if (!world.HasValue || item[num2 + 1].Bits == world)
					{
						list.Add(new Gate(town, item[0].Bits, item[num2 + 1].Bits, PvfSpecialFields.OptionalInteger(item, "need level") ?? 1, PvfSpecialFields.Integers(item, "need quest"), PvfSpecialFields.Integers(item, "off quest")));
					}
				}
			}
		}
		if ((from g in list
			group g by (Town: g.Town, Area: g.Area)).Any((IGrouping<(int Town, int Area), Gate> g) => g.Count() != 1))
		{
			throw new InvalidDataException("Duplicate town dungeon gate");
		}
		Gates = list.AsReadOnly();
	}

	public bool Allows(int world, uint town, uint area, int level, IReadOnlyCollection<uint> completed)
	{
		return Gates.Any((Gate g) => g.World == world && g.Town == town && g.Area == area && level >= g.MinimumLevel && g.RequiredQuests.All((int q) => q > 0 && completed.Contains((uint)q)) && !g.ExcludedQuests.Any((int q) => q > 0 && completed.Contains((uint)q)));
	}
}
