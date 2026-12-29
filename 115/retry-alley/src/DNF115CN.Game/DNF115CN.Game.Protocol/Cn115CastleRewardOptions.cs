using System.IO;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115CastleRewardOptions
{
	public bool ChestUsesNamedDrops { get; set; }

	public string? Source { get; set; }

	public void Validate()
	{
		if (ChestUsesNamedDrops && string.IsNullOrWhiteSpace(Source))
		{
			throw new InvalidDataException("Castle local chest rewards require explicit provenance");
		}
	}
}
