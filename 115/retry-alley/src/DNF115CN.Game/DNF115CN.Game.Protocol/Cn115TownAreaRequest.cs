namespace DNF115CN.Game.Protocol;

public readonly record struct Cn115TownAreaRequest(uint TownId, uint AreaId, ushort X, ushort Y, byte Direction, byte[] Trailer);
