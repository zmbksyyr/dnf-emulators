using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class OptionTransferCn115
{
	public sealed record Request(byte Space, short Slot, uint Item, byte Index, short SourceSlot, uint SourceItem, byte SourceIndex, short TicketSlot, int Opaque, ushort CollectionOption);

	public sealed record LevelRequest(byte Space, short Slot, uint Item, short SourceSlot, uint SourceItem, short TicketSlot);

	public const ushort OpCode = 2014;

	public const ushort LevelOpCode = 2013;

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 32)
		{
			throw new InvalidDataException("Invalid CN115 transfer request extent");
		}
		int num = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(22));
		if ((num < 0 || num > 65535) ? true : false)
		{
			throw new InvalidDataException("Invalid collection option");
		}
		Request request = new Request(body[1], BinaryPrimitives.ReadInt16LittleEndian(body.Slice(2)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4)), body[8], BinaryPrimitives.ReadInt16LittleEndian(body.Slice(9)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(11)), body[15], BinaryPrimitives.ReadInt16LittleEndian(body.Slice(16)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(18)), (ushort)num);
		byte space = request.Space;
		bool flag = ((space == 0 || space == 3) ? true : false);
		bool flag2 = !flag || request.Slot < 0;
		if (!flag2)
		{
			uint item = request.Item;
			bool flag3 = ((item > int.MaxValue || item == 0) ? true : false);
			flag2 = flag3;
		}
		bool flag4 = flag2 || request.Index > 3 || request.SourceIndex > 3 || request.TicketSlot < 0;
		if (!flag4)
		{
			bool flag3;
			if (num == 0)
			{
				bool flag5 = request.SourceSlot < 0;
				if (!flag5)
				{
					uint item = request.SourceItem;
					bool flag6 = ((item > int.MaxValue || item == 0) ? true : false);
					flag5 = flag6;
				}
				flag3 = flag5;
			}
			else
			{
				flag3 = request.SourceSlot != 0 || request.SourceItem != 0 || request.SourceIndex != 0;
			}
			flag4 = flag3;
		}
		if (flag4)
		{
			throw new InvalidDataException("Invalid CN115 transfer target or source");
		}
		return request;
	}

	public static LevelRequest ParseLevel(ReadOnlySpan<byte> body)
	{
		if (body.Length != 32 || body[14] != 2 || BinaryPrimitives.ReadInt32LittleEndian(body.Slice(21)) != 1)
		{
			throw new InvalidDataException("Unsupported CN115 level-transfer action");
		}
		LevelRequest levelRequest = new LevelRequest(body[1], BinaryPrimitives.ReadInt16LittleEndian(body.Slice(2)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4)), BinaryPrimitives.ReadInt16LittleEndian(body.Slice(8)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(10)), BinaryPrimitives.ReadInt16LittleEndian(body.Slice(15)));
		byte space = levelRequest.Space;
		bool flag = ((space == 0 || space == 3) ? true : false);
		bool flag2 = !flag || levelRequest.Slot < 0;
		if (!flag2)
		{
			uint item = levelRequest.Item;
			bool flag3 = ((item > int.MaxValue || item == 0) ? true : false);
			flag2 = flag3;
		}
		bool flag4 = flag2 || levelRequest.SourceSlot < 0;
		if (!flag4)
		{
			uint item = levelRequest.SourceItem;
			bool flag3 = ((item > int.MaxValue || item == 0) ? true : false);
			flag4 = flag3;
		}
		if (flag4 || levelRequest.TicketSlot < 0)
		{
			throw new InvalidDataException("Invalid CN115 level-transfer target or source");
		}
		return levelRequest;
	}

	public static byte[] Success(bool level = false, byte completionFlag = 0)
	{
		if (level)
		{
			return new byte[2] { 1, completionFlag };
		}
		return new byte[1] { 1 };
	}
}
