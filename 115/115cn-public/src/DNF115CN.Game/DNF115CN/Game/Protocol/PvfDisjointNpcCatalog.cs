using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed class PvfDisjointNpcCatalog
{
	private readonly Dictionary<uint, int> npcs = new Dictionary<uint, int>();

	public int Count => npcs.Count;

	public PvfDisjointNpcCatalog(string path)
		: this(PvfCatalogInput.Read(path))
	{
	}

	public PvfDisjointNpcCatalog(JsonElement source)
	{
		foreach (JsonElement item in source.GetProperty("npcs").EnumerateArray())
		{
			npcs.Add(item.GetProperty("id").GetUInt32(), item.GetProperty("disjointItem").GetInt32());
		}
		if (npcs.Count == 0)
		{
			throw new InvalidDataException("Disjoint NPC catalog is empty");
		}
	}

	public bool IsEquipmentJournalWindow(uint npc)
	{
		if (npc == 400001692)
		{
			return Allows(npc);
		}
		return false;
	}

	public bool RegistersEquipment(uint npc)
	{
		if (Role(npc) != 1)
		{
			return IsEquipmentJournalWindow(npc);
		}
		return true;
	}

	public bool Allows(uint npc)
	{
		return npcs.ContainsKey(npc);
	}

	public int? Role(uint npc)
	{
		if (!npcs.TryGetValue(npc, out var value))
		{
			return null;
		}
		return value;
	}
}
