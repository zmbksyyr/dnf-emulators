using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record InventoryTravelUpdate(CharacterRecord Before, CharacterLocation Destination, IReadOnlyList<QuestRecord> Active, IReadOnlyList<uint> Completed, IReadOnlyList<ushort> Complete);
