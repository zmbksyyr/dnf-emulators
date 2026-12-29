namespace DNF115CN.Persistence;

public sealed record OdysseyGrowth(long Experience, byte Level, byte Awakening, byte EquipmentSlots, ushort[] ClearQuests, OdysseyRewardDebt[] Rewards);
