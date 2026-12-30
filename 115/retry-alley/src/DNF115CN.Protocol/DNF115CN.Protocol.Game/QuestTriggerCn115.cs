using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public readonly record struct QuestTriggerCn115(ushort Quest, uint Value, byte Mode)
{
	public static byte[] BuildResponse(ushort quest, uint progress, byte[] trailer)
	{
		bool flag = ((quest == 0 || quest == ushort.MaxValue) ? true : false);
		if (flag || trailer.Length != 9)
		{
			throw new ArgumentException("Invalid quest progress response");
		}
		byte[] array = new byte[16]
		{
			1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), quest);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(3), progress);
		trailer.CopyTo(array, 7);
		return array;
	}

	public static bool TryParse(ReadOnlySpan<byte> body, out QuestTriggerCn115 request)
	{
		request = default(QuestTriggerCn115);
		if (body.Length != 16 || BinaryPrimitives.ReadUInt16LittleEndian(body) != 33 || body.Slice(9).IndexOfAnyExcept((byte)0) >= 0)
		{
			return false;
		}
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2));
		if ((num == 0 || num == ushort.MaxValue) ? true : false)
		{
			return false;
		}
		request = new QuestTriggerCn115(num, BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4)), body[8]);
		return true;
	}
}
