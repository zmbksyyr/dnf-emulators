using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record SkinOwnership(uint[] Character, uint[] Account)
{
	public IReadOnlyDictionary<uint, long> CharacterExpirations { get; init; } = new Dictionary<uint, long>();

	public IReadOnlyDictionary<uint, long> AccountExpirations { get; init; } = new Dictionary<uint, long>();
}
