using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed class PvfTownQuestContext
{
	private const int NpcRangePadding = 40;

	private readonly Dictionary<(uint Town, uint Area), HashSet<ushort>> gates = new Dictionary<(uint, uint), HashSet<ushort>>();

	private readonly Dictionary<int, List<PvfQuestObjectives.Placement>> positions = new Dictionary<int, List<PvfQuestObjectives.Placement>>();

	public PvfTownQuestContext(string path)
		: this(PvfCatalogInput.Read(path))
	{
	}

	public PvfTownQuestContext(JsonElement source)
	{
		foreach (JsonElement item in source.GetProperty("areas").EnumerateArray())
		{
			uint uInt = item.GetProperty("town").GetUInt32();
			uint uInt2 = item.GetProperty("area").GetUInt32();
			if (!gates.TryGetValue((uInt, uInt2), out HashSet<ushort> value))
			{
				value = (gates[(uInt, uInt2)] = new HashSet<ushort>());
			}
			value.UnionWith(from q in item.GetProperty("gateQuests").EnumerateArray()
				select q.GetUInt16());
			foreach (JsonElement item2 in item.GetProperty("npcs").EnumerateArray())
			{
				int @int = item2.GetProperty("npc").GetInt32();
				if (!positions.TryGetValue(@int, out List<PvfQuestObjectives.Placement> value2))
				{
					value2 = (positions[@int] = new List<PvfQuestObjectives.Placement>());
				}
				value2.Add(checked(new PvfQuestObjectives.Placement((int)uInt, (int)uInt2, item2.GetProperty("x").GetInt32(), item2.GetProperty("y").GetInt32())));
			}
		}
		if (gates.Count == 0)
		{
			throw new InvalidDataException("Empty town quest context");
		}
	}

	public bool Refreshes(uint town, uint area, ushort quest)
	{
		if (gates.TryGetValue((town, area), out HashSet<ushort> value))
		{
			return value.Contains(quest);
		}
		return false;
	}

	public bool HasNpc(int npc)
	{
		return positions.ContainsKey(npc);
	}

	public bool Contains(PvfQuestObjectives.NpcRange range, PvfQuestObjectives.Placement position)
	{
		if (positions.TryGetValue(range.Npc, out List<PvfQuestObjectives.Placement> value))
		{
			return value.Any((PvfQuestObjectives.Placement npc) => npc.Town == position.Town && npc.Area == position.Area && Math.Abs((long)npc.X - (long)position.X) <= (long)range.RangeX + 40L && Math.Abs((long)npc.Y - (long)position.Y) <= (long)range.RangeY + 40L);
		}
		return false;
	}
}
