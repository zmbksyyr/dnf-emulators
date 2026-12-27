namespace DNF115CN.Persistence;

public readonly record struct CharacterOrderChange(bool Swap, bool Before, CharacterPosition Source, CharacterPosition Target);
