using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed class PvfTownQuestContext
{
	private const int NpcRangePadding = 40;

	// Local dialogue admission policy, distinct from authored [reach the range].
	// Real Q3298 callbacks arrive while talking to NPC40 at offsets (-199,-95),
	// (-166,-2), (-64,+78) and (-41,+59). The old 40px box rejected every one.
	private const int DialogueRangeX = 200;
	private const int DialogueRangeY = 100;

	private readonly Dictionary<(uint Town, uint Area), HashSet<ushort>> gates = new Dictionary<(uint, uint), HashSet<ushort>>();

	private readonly Dictionary<int, List<PvfQuestObjectives.Placement>> positions = new Dictionary<int, List<PvfQuestObjectives.Placement>>();

	private readonly Dictionary<int,PvfLifeQuestSite> lifeSites;

	public PvfLifeQuestSite? LifeSite(int npc) => lifeSites.GetValueOrDefault(npc);

	public bool CanDeliverLifeGift(int npc, byte level, PvfQuestObjectives.Placement position)
	{
		if (!lifeSites.TryGetValue(npc, out var target) || level < target.MinimumLevel ||
			position.Town != target.Town || position.Area != target.Area) return false;
		// [SERVER_POLICY] A trigger identifies the quest, not a building. Resolve overlapping
		// dialogue boxes to the unique nearest site only. Ambiguous ties are not hand-ins.
		long Distance(PvfLifeQuestSite site)
		{
			long dx = Math.Abs((long)position.X - site.X), dy = Math.Abs((long)position.Y - site.Y);
			return site.Town == position.Town && site.Area == position.Area && dx <= DialogueRangeX && dy <= DialogueRangeY
				? dx * dx + dy * dy : long.MaxValue;
		}
		long distance = Distance(target);
		return distance != long.MaxValue && lifeSites.Values.All(s => s.Npc == npc || Distance(s) > distance);
	}

	public PvfTownQuestContext(string path)
		: this(PvfCatalogInput.Read(path))
	{
	}

	public PvfTownQuestContext(JsonElement source)
	{
		lifeSites = source.TryGetProperty("lifeQuestSites", out var sites)
			? (sites.Deserialize<PvfLifeQuestSite[]>() ?? []).ToDictionary(s => s.Npc) : new();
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

	public bool NearNpc(int npc, PvfQuestObjectives.Placement position)
	{
		return NearNpc(npc, position, 0, 0);
	}

	public bool CanTalkToNpc(int npc, PvfQuestObjectives.Placement position)
	{
		// [SERVER_POLICY] The pinned 38/1 map imports Common/Gate_Seria.map, not a local [NPC] block.
        // Anchor only its dialogue at the observed C33 location. Never extend range objectives or gifts.
        if (npc == 2 && position.Town == 38 && position.Area == 1 && gates.ContainsKey((38u,1u))
            && Math.Abs((long)position.X - 544) <= DialogueRangeX && Math.Abs((long)position.Y - 311) <= DialogueRangeY)
            return true;
        return positions.TryGetValue(npc, out var placements) && placements.Any(candidate =>
			candidate.Town == position.Town && candidate.Area == position.Area
			&& Math.Abs((long)candidate.X - position.X) <= DialogueRangeX
			// C33/4873, town 38/0: (1073,267) speaks to (1227,164); a 100px cutoff cost 6.25s.
            && Math.Abs((long)candidate.Y - position.Y) <= (position.Town == 38 && position.Area == 0 && npc == 1 ? 108 : DialogueRangeY));
	}

	public bool Contains(PvfQuestObjectives.NpcRange range, PvfQuestObjectives.Placement position)
	{
		return NearNpc(range.Npc, position, range.RangeX, range.RangeY);
	}

	private bool NearNpc(int npc, PvfQuestObjectives.Placement position, int rangeX, int rangeY)
	{
		if (positions.TryGetValue(npc, out List<PvfQuestObjectives.Placement> placements))
		{
			return placements.Any((PvfQuestObjectives.Placement candidate) => candidate.Town == position.Town && candidate.Area == position.Area && Math.Abs((long)candidate.X - (long)position.X) <= (long)rangeX + NpcRangePadding && Math.Abs((long)candidate.Y - (long)position.Y) <= (long)rangeY + NpcRangePadding);
		}
		return false;
	}
}
