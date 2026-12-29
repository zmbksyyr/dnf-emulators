namespace DNF115CN.Game.Protocol;

public sealed record WisdomMaterialRule(int ItemId, int Rolls, decimal ChancePercent, int CountMin, int CountMax);
