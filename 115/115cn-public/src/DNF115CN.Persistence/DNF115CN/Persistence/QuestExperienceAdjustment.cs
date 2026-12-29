namespace DNF115CN.Persistence;

public sealed record QuestExperienceAdjustment(ushort Previous, ushort Next, long TotalExperience, byte Level);
