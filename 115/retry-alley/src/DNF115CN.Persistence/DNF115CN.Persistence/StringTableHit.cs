namespace DNF115CN.Persistence;

public sealed record StringTableHit(int Table, string Key, string Value)
{
	public string Reference => $"<{Table}::{Key}>";
}
