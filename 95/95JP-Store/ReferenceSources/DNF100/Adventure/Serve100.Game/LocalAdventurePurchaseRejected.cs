using System;

namespace Serve100.Game;

public sealed class LocalAdventurePurchaseRejected(ushort code, string reason) : Exception(reason)
{
	public ushort Code { get; } = code;
}
