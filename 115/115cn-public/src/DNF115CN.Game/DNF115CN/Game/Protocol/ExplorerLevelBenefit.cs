using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed record ExplorerLevelBenefit(IReadOnlyDictionary<string, int> Stats, decimal ClearExperiencePercent);
