using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record QuestMaterialConsumption(QuestItemConsumption[] Items, IReadOnlyDictionary<uint, uint> Shared);
