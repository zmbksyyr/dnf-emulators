using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed record GmWeiyangItem(string Kind, uint Item, string Trade, int Count, WeiyangOddCn115.Option[]? OddOptions = null, int[]? CompassOptions = null, int[]? AdditionalOptions = null);
