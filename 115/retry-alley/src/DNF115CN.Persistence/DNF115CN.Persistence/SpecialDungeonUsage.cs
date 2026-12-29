using System.Text.Json.Serialization;

namespace DNF115CN.Persistence;

public sealed record SpecialDungeonUsage(string Period, string Counter, int Stage, int Amount, int Maximum, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ExpectedCount = null)
{
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool CheckOnly { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool AccountScope { get; init; }
}
