namespace DNF115CN.Persistence;

public readonly record struct CharacterLocation(uint TownId, uint AreaId, ushort X, ushort Y, byte State);
