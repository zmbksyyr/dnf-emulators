using System.Collections.Generic;

namespace PvfLib;

public class RidableObjectScript
{
	public int SelectCount { get; set; }

	public bool Regenerate { get; set; }

	public int MinimapIcon { get; set; } = -1;

	public List<RidableObject> Objects { get; set; } = new List<RidableObject>();
}
