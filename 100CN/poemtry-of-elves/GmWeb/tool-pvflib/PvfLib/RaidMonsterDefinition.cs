using System.Collections.Generic;

namespace PvfLib;

public sealed class RaidMonsterDefinition
{
	public int DungeonId { get; set; }

	public List<int> NamedMonsterIds { get; } = new List<int>();

	public int BossMonsterId { get; set; }

	public List<int> InfectMonsterIds { get; } = new List<int>();
}
