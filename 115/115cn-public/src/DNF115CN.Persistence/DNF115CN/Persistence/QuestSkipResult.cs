using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record QuestSkipResult(CharacterRecord Character, IReadOnlyList<ushort> Completed)
{
    public bool InventoryChanged { get; init; }
}
