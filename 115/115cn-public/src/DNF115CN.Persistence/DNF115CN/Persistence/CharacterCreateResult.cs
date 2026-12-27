namespace DNF115CN.Persistence;

public sealed record CharacterCreateResult(CharacterCreateOutcome Outcome, CharacterRecord? Character);
