using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

// The two native senders agree on field order, not on an operation or reply.
public readonly record struct ConnectedQuestRequestCn115(uint RecordValue, uint LookupValue)
{
	public const ushort Command = 1746;
	public const int BodyLength = 8;

	public static bool TryParse(ReadOnlySpan<byte> body, out ConnectedQuestRequestCn115 request)
	{
		request = default;
		if (body.Length != BodyLength)
			return false;

		request = new ConnectedQuestRequestCn115(BinaryPrimitives.ReadUInt32LittleEndian(body),
			BinaryPrimitives.ReadUInt32LittleEndian(body[4..]));
		return true;
	}
}
