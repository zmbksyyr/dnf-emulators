using System.Collections.Generic;

namespace PvfLib;

public class SpecialPassiveObjectInfo
{
	public int ObjectCode { get; set; }

	public int X { get; set; }

	public int Y { get; set; }

	public int Flags { get; set; }

	public List<SpecialPassiveObjectSpawnInfo> Spawns { get; set; } = new List<SpecialPassiveObjectSpawnInfo>();

	public List<HellPartyMapEntry> HellPartyEntries { get; set; } = new List<HellPartyMapEntry>();
}
