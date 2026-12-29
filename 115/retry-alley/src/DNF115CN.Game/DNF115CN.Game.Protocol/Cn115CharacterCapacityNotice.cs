using System;
using System.Buffers.Binary;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Known capacity projections only: mode-2 roster header and configured C5
/// refusal. No candidate count/limit message, unsolicited frame or slot grant.
/// An independent request/notice is not established by these two projections.
/// </summary>
public static class Cn115CharacterCapacityNoticeHandler
{
	public static void ProjectRoster(Span<byte> header, int capacity, int count)
	{
		if (header.Length != 15 || header[0] != 2 || capacity is < 1 or > CharacterRosterCn115.MaximumEntries
			|| count is < 0 or > CharacterRosterCn115.MaximumEntries)
			throw new ArgumentException("Invalid roster capacity projection");
		// Never hide existing entries when an operator lowers the configured base.
		BinaryPrimitives.WriteUInt16LittleEndian(header[CharacterRosterCn115.CapacityOffset..], (ushort)capacity);
		BinaryPrimitives.WriteUInt16LittleEndian(header[CharacterRosterCn115.CountOffset..], (ushort)count);
	}

	public static byte[] CreationRefusal(ushort configuredStatus)
	{
		byte[] body = new byte[8];
		BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), configuredStatus);
		return body;
	}
}
