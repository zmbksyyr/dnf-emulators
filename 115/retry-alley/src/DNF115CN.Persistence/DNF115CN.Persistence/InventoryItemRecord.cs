using System.Text.Json.Serialization;

namespace DNF115CN.Persistence;

public sealed record InventoryItemRecord(long Instance, uint Item, ItemAddress Address, byte[] State, byte[] Sockets, byte[] Auxiliary)
{
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public byte[]? Fusion { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public uint AvatarSuffix { get; init; }
}
