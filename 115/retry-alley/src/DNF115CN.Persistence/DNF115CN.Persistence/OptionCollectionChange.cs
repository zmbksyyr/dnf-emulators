namespace DNF115CN.Persistence;

public sealed record OptionCollectionChange(int Part, ushort Option, uint Expected, int Delta, uint Maximum);
