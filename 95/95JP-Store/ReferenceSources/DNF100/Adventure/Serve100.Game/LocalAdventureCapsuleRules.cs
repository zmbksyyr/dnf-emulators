namespace Serve100.Game;

public sealed record LocalAdventureCapsuleRules(ulong NeedMinimumExperience, ulong MaximumExperience, uint MaximumCount, byte MinimumLevel, byte MaximumLevel, ulong GiveExperience);
