using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace DNF115CN.Game.Protocol;

public sealed record PvfAdventureTemplates(PvfAdventureEnvelope Ordinary, PvfAdventureEnvelope Quest, Dictionary<string, int[]> OrdinaryVariants)
{
	[JsonIgnore]
	public bool ExperimentalCheckpointQuests { get; init; }
}
