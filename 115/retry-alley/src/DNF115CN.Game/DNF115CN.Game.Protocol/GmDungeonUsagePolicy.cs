using System;

namespace DNF115CN.Game.Protocol;

public sealed record GmDungeonUsagePolicy(Guid? RuleId = null, int? ReviveLimit = null, int? PotionLimit = null);
