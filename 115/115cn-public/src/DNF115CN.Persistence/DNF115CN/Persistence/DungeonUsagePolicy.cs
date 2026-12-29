using System;

namespace DNF115CN.Persistence;

public sealed record DungeonUsagePolicy(Guid? RuleId = null, int? ReviveLimit = null, int? PotionLimit = null);
