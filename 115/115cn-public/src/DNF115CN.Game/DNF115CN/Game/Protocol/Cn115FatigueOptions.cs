namespace DNF115CN.Game.Protocol;

public sealed class Cn115FatigueOptions
{
	public ushort OrdinaryRoomCost { get; set; } = 1;

    public ushort OrdinaryMinimumEntry { get; set; } = 1;

	public ushort DailyLimit { get; set; } = 156;

	public ushort BlackDiamondBonus { get; set; } = 32;

	public int UtcOffsetMinutes { get; set; } = 480;

	public int ResetHour { get; set; } = 6;

	public byte GrowthFatigueReduction { get; set; } = 1;

	public string Source { get; set; } = "Nonofficial local policy: 156 plus 32 for active Black Diamond per day at UTC+08 06:00; active growth contract reduces each nominal paid entry by 1; PVF minimum entry rules remain";
}
