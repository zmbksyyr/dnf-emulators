using System;

namespace DNF115CN.Protocol.Game;

public sealed record WireMailCn115(long Id, uint Item, uint Quantity, byte[] State, string Sender, uint Lifetime, bool Avatar = false, bool Creature = false, uint Gold = 0u)
{
	public byte[] Sockets { get; set; } = Array.Empty<byte>();

	public byte[] Auxiliary { get; set; } = Array.Empty<byte>();

	public uint AvatarSuffix { get; set; }
}
