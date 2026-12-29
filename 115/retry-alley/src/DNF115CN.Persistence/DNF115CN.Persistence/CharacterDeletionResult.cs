using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record CharacterDeletionResult(long CharacterId, IReadOnlyList<CharacterRecord> Remaining);
