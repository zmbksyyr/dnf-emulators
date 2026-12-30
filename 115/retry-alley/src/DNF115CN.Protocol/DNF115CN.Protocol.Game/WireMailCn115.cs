using System;

namespace DNF115CN.Protocol.Game;

public sealed record WireMailCn115(long Id, uint Item, uint Quantity, byte[] State, string Sender, uint Lifetime, bool Avatar = false, bool Creature = false, uint Gold = 0u)
{
	// Native regular-token mail uses the first currency scalar for its face
	// value and one real trade_point item for the claimable attachment.
	public uint TokenAmount { get; init; }

	public byte[] Sockets { get; init; } = Array.Empty<byte>();

	public byte[] Auxiliary { get; init; } = Array.Empty<byte>();

	public uint AvatarSuffix { get; init; }
}
