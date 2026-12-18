namespace PvfLib;

public class MapSpecificationItem
{
	public string Type { get; set; }

	public int X { get; set; }

	public int Y { get; set; }

	public int Index { get; set; }

	public int[] LayeredMapIds { get; set; }

	public int[] MapCandidates { get; set; }
}
