namespace DNF115CN.Persistence;

public sealed record OdysseyRewardDebt(string Key, uint Item, uint Count, bool Mail = false, byte? EquipmentGrade = null);
