using System;

namespace DNF115CN.Protocol.Game;

/// <summary>
/// The fixed CN115 client registers its auction service consumer at C0/183.
/// The consumer reads two bytes: service kind, then availability. This is a
/// service-state notification only; it does not establish a trading contract.
/// </summary>
public static class AuctionServiceCn115
{
	public enum ServiceKind : byte
	{
		Auction = 0,
		GoldConsignment = 1
	}

	public const ushort StateNotification = 183;

	/// <summary>
	/// Availability must come from a ready backend for this exact client wire
	/// contract. Never infer it from unverified legacy auction opcode settings.
	/// </summary>
	public static byte[] BuildState(ServiceKind service, bool available)
	{
		if (service != ServiceKind.Auction && service != ServiceKind.GoldConsignment)
		{
			throw new ArgumentOutOfRangeException(nameof(service));
		}

		return new byte[] { (byte)service, available ? (byte)1 : (byte)0 };
	}
}
