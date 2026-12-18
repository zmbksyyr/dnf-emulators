namespace PvfLib;

public class TownArea
{
	public int Id { get; set; }

	public string MapPath { get; set; }

	public int[] MinimapRect { get; set; }

	public string AreaType { get; set; }

	public int LinkedId { get; set; } = -1;

	public int LinkedId2 { get; set; } = -1;

	public TownPermission Permission { get; set; }
}
