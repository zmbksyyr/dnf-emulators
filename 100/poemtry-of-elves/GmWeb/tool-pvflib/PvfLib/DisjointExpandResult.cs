namespace PvfLib;

public sealed class DisjointExpandResult
{
	public bool Enabled { get; set; }

	public int ItemTemplateId { get; set; }

	public double LevelDivisor { get; set; }

	public double GreatChancePercent { get; set; }

	public double NormalChancePercent { get; set; }
}
