using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115TutorialRoomOptions
{
	public string BodyHex { get; set; } = string.Empty;

	public bool Compressed { get; set; }

	public List<ushort> NonBlockingEntities { get; set; } = new List<ushort>();
}
