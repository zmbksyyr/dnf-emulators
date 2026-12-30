using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfBoostUpTrainingEquipmentGroups
{
	private readonly Dictionary<int, HashSet<uint>> groups = new Dictionary<int, HashSet<uint>>();

	public PvfBoostUpTrainingEquipmentGroups(IReadOnlyList<PvfToken> tokens)
	{
		int? num = null;
		foreach (PvfSection item in PvfTokens.Sections(tokens, quotedLabels: false))
		{
			if (item.Name == "index")
			{
				PvfToken pvfToken = item.Values.Single();
				if (!pvfToken.IsInteger || pvfToken.Bits < 0)
				{
					throw new InvalidDataException("Invalid training equipment group index");
				}
				num = pvfToken.Bits;
			}
			else
			{
				if (!(item.Name == "list"))
				{
					continue;
				}
				IReadOnlyList<PvfToken> values = item.Values;
				if (num.HasValue)
				{
					int valueOrDefault = num.GetValueOrDefault();
					if (!values.Any((PvfToken t) => !t.IsInteger || t.Bits <= 0) && groups.TryAdd(valueOrDefault, values.Select((PvfToken t) => (uint)t.Bits).ToHashSet()))
					{
						continue;
					}
				}
				throw new InvalidDataException("Invalid training equipment group");
			}
		}
		if (groups.Count == 0)
		{
			throw new InvalidDataException("Missing training equipment groups");
		}
	}

	public bool Contains(IEnumerable<int> indices, uint item)
	{
		return indices.Any(delegate(int i)
		{
			if (!groups.TryGetValue(i, out HashSet<uint> value))
			{
				throw new InvalidDataException("Missing authored training equipment group " + i);
			}
			return value.Contains(item);
		});
	}
}
