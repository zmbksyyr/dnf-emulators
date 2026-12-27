namespace DNF115CN.Persistence;

public sealed record PackageMember(uint Item, int Count, string Extra, ItemIndexRow? Row);
