using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record BoostUpTrainingStart(BoostUpTrainingState State, byte ExpectedLevel, long ExpectedExperience, byte Level, long Experience, ushort[]? ClearQuests = null, byte SlotUnlocks = 0, long ValidUntil = 0L, byte? ExpectedGrowth = null, byte? ExpectedAwakening = null, byte? Awakening = null, IReadOnlyDictionary<ushort, byte>? ExpectedAnswers = null, IReadOnlyDictionary<ushort, byte>? ClearedAnswers = null, string? StoryIdentity = null);
