using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public static class PvfRaidTownGate
{
	public static RaidTownPosition Read(int town, PvfToken[] tokens)
	{
		List<RaidTownPosition> list = new List<RaidTownPosition>();
		foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(tokens, "area"))
		{
			int num = item.ToList().FindIndex((PvfToken t) => t.Label == "gate");
			if (num >= 0)
			{
				if (item.Count < 1 || !item[0].IsInteger || num + 2 >= item.Count || !item[num + 1].IsInteger || !item[num + 2].IsInteger)
				{
					throw new InvalidDataException("Invalid raid town gate");
				}
				list.Add(checked(new RaidTownPosition(town, item[0].Bits, (ushort)item[num + 1].Bits, (ushort)item[num + 2].Bits)));
			}
		}
		return list.Distinct().Single();
	}

	public static RaidTownPosition Read(PvfGameContent content, PvfRaidCatalog raid)
	{
		int num = raid.Integers("waiting room")[0];
		return Read(num, content.Source.Read(content.Documents.Resolve("town", content.Documents.Index("town")[num])).ToArray());
	}
}
