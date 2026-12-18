namespace PvfLib;

public class MonsterInfo
{
	public int? MonsterId { get; set; }

	public int? NpcId { get; set; }

	public int? AutoLv { get; set; }

	public int? Lv { get; set; }

	public int? X { get; set; }

	public int? Y { get; set; }

	public int? Z { get; set; }

	public int? ConditionalParam0 { get; set; }

	public int? ConditionalParam1 { get; set; }

	public int? ConditionalParam2 { get; set; }

	public int? RandomDropCnt { get; set; }

	public int? SpecifyDropCnt { get; set; }

	public string Fixed { get; set; }

	public MonsterType Type { get; set; }
}
