using System;

namespace DNF115CN.Persistence;

public sealed record CharacterFatigueConsumption(CharacterFatigueState? Expected, string Day, ushort Limit, ushort Cost)
{
	public bool Waived { get; init; }

	public ushort Discount { get; init; }

	public ushort BonusLimit { get; init; }

	public int Charged
	{
		get
		{
			if (!Waived)
			{
				return Cost - Discount;
			}
			return 0;
		}
	}

	public int Available
	{
		get
		{
			if (!Waived)
			{
				return Math.Max(0, Limit - BonusLimit - ((Expected?.Day == Day) ? Expected.BasicUsed : 0)) + Math.Max(0, BonusLimit - ((Expected?.Day == Day) ? Expected.BonusUsed : 0));
			}
			return 65535;
		}
	}
}
