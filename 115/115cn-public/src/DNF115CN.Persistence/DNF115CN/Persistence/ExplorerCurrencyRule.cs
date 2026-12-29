namespace DNF115CN.Persistence;

public sealed record ExplorerCurrencyRule(byte Shop, uint Maximum, uint ExperiencePerPoint, uint PointsPerStep, bool ResetPoints);
