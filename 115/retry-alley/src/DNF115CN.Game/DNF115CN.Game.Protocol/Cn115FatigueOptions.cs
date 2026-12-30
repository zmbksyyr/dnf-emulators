namespace DNF115CN.Game.Protocol;

public sealed class Cn115FatigueOptions
{
    /// <summary>[SERVER_POLICY] Enable the authored account daily fatigue-use reward on this local server.</summary>
    public bool DailyRewardEnabled { get; set; } = true;

    /// <summary>[SERVER_POLICY] Unclaimed reward mail expires after this many days.</summary>
    public int DailyRewardMailDays { get; set; } = 30;

	public ushort DailyLimit { get; set; } = 156;

	public ushort BlackDiamondBonus { get; set; } = 32;

	public int UtcOffsetMinutes { get; set; } = 480;

	public int ResetHour { get; set; } = 6;

	public byte GrowthFatigueReduction { get; set; } = 1;

	/// <summary>
	/// Local ordinary/story dungeon policy.  PVF [room use fatigue] overrides
	/// this value when a profile authors one; the fallback is one point per
	/// newly entered room.
	/// </summary>
	public ushort OrdinaryRoomCost { get; set; } = 1;

	/// <summary>Minimum fatigue required to create an ordinary/story run.</summary>
	public ushort OrdinaryMinimumEntry { get; set; } = 1;

	public string Source { get; set; } = "Nonofficial local policy: 156 plus 32 for active Black Diamond per day at UTC+08 06:00; active growth contract reduces each nominal paid entry by 1; PVF minimum entry rules remain";
}
