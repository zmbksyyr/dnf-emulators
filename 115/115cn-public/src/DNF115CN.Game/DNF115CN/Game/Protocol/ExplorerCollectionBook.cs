using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed record ExplorerCollectionBook(IReadOnlyList<ExplorerCollectionGroup> Groups, IReadOnlyDictionary<uint, uint> Conversions)
{
	public uint? Resolve(uint item)
	{
		if (Groups.Any((ExplorerCollectionGroup g) => g.NoConversion && g.Items.Contains(item)))
		{
			return item;
		}
		uint canonical = Conversions.GetValueOrDefault(item, item);
		if (!Groups.Any((ExplorerCollectionGroup g) => g.Items.Contains(canonical)))
		{
			return null;
		}
		return canonical;
	}
}
