namespace PvfLib;

public sealed class TimedMonsterSpawnInfo
{
	public int DelayMilliseconds { get; set; }

	public int Level { get; set; }

	public int MonsterId { get; set; }

	public int X { get; set; }

	public int Y { get; set; }

	public int Z { get; set; }

	public int Flags { get; set; }
}
