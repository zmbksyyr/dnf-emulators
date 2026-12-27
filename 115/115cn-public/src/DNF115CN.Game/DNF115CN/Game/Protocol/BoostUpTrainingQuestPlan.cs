using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed record BoostUpTrainingQuestPlan(ushort[] Completed, Dictionary<ushort, byte> Answers);
