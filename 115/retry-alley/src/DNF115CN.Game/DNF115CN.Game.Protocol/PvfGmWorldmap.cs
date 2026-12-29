using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public static class PvfGmWorldmap
{
	public sealed record Entry(int Dungeon, string? Condition = null, int? Quest = null);

	public static Entry[] Entries(IReadOnlyList<PvfToken> tokens, IReadOnlySet<int> knownDungeons, IReadOnlySet<int>? knownQuests = null)
	{
		List<Entry> list = new List<Entry>();
		foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(tokens, "dungeon"))
		{
			if (item.Count > 0 && item.All((PvfToken t) => t.IsInteger && t.Bits > 0 && (knownDungeons.Contains(t.Bits) || (knownQuests != null && !knownQuests.Contains(t.Bits)))))
			{
				list.AddRange(from t in item
					where knownDungeons.Contains(t.Bits)
					select new Entry(t.Bits));
				continue;
			}
			int num = 0;
			while (num < item.Count)
			{
				if (!item[num].IsInteger)
				{
					throw new InvalidDataException("Invalid world-map dungeon entry.");
				}
				int bits = item[num++].Bits;
				bool flag = num < item.Count;
				if (flag)
				{
					byte kind = item[num].Kind;
					bool flag2 = ((kind == 3 || kind == 6) ? true : false);
					flag = flag2;
				}
				string text = (flag ? item[num++].Label : null);
				switch (text)
				{
				case null:
				case "is clear quest":
				case "in progress":
					flag = true;
					break;
				default:
					flag = false;
					break;
				}
				if (!flag || num >= item.Count || !item[num].IsInteger)
				{
					throw new InvalidDataException("Invalid world-map quest condition.");
				}
				int bits2 = item[num++].Bits;
				if (knownDungeons.Contains(bits))
				{
					list.Add(new Entry(bits, text, (bits2 > 0) ? new int?(bits2) : ((int?)null)));
				}
			}
		}
		return list.Distinct().ToArray();
	}
}
