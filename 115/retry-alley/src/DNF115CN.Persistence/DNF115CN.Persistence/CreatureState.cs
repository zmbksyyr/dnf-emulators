namespace DNF115CN.Persistence;

public sealed record CreatureState(long Instance, uint Item, uint Key, uint Experience, byte Satiety, byte[] Name, int Fraction = 0);
