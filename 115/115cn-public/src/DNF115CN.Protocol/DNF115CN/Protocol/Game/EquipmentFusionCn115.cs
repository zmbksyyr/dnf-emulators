using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class EquipmentFusionCn115
{
	public sealed record Request(short Slot, uint Item, byte Space, short StoneSlot, uint Stone, byte StoneSpace, int Extra, byte Context);

	public const ushort FuseOpCode = 1739;

	public const ushort SeparateOpCode = 1740;

	public static uint StoneId(ReadOnlySpan<byte> state)
	{
		if (state.Length != 212)
		{
			throw new InvalidDataException("Invalid fusion instance");
		}
		return BinaryPrimitives.ReadUInt32LittleEndian(state.Slice(124));
	}

	public static byte[] WithStone(byte[] state, uint stone)
	{
		if (state.Length != 212 || stone > int.MaxValue)
		{
			throw new InvalidDataException("Invalid fusion instance");
		}
		byte[] array = state.ToArray();
		array[123] = (byte)((array[123] & -5) | ((stone != 0) ? 4 : 0));
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(124), stone);
		return array;
	}

	public static Request Parse(ReadOnlySpan<byte> body, bool separate)
	{
		if (body.Length != (separate ? 16 : 32))
		{
			throw new InvalidDataException("Invalid fusion request extent");
		}
		Request request = new Request(BinaryPrimitives.ReadInt16LittleEndian(body), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(2)), body[6], (short)((!separate) ? BinaryPrimitives.ReadInt16LittleEndian(body.Slice(7)) : 0), (!separate) ? BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(9)) : 0u, (byte)((!separate) ? body[13] : 0), (!separate) ? BinaryPrimitives.ReadInt32LittleEndian(body.Slice(14)) : 0, body[separate ? 7 : 18]);
		bool flag = request.Slot < 0;
		if (!flag)
		{
			uint item = request.Item;
			bool flag2 = ((item > int.MaxValue || item == 0) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			byte space = request.Space;
			bool flag2 = ((space == 0 || space == 3) ? true : false);
			flag3 = !flag2;
		}
		bool flag4 = flag3;
		if (!flag4)
		{
			bool flag2 = !separate;
			if (flag2)
			{
				bool flag5 = request.StoneSlot < 0;
				if (!flag5)
				{
					uint item = request.Stone;
					bool flag6 = ((item > int.MaxValue || item == 0) ? true : false);
					flag5 = flag6;
				}
				flag2 = flag5 || request.StoneSpace != 0;
			}
			flag4 = flag2;
		}
		if (flag4)
		{
			throw new InvalidDataException("Invalid fusion target or source");
		}
		return request;
	}

	public static byte[] Success(Request r, short? returnedSlot = null, uint returnedItem = 0u)
	{
		byte[] array = new byte[(!returnedSlot.HasValue) ? 9 : 15];
		array[0] = 1;
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(1), r.Slot);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(3), r.Item);
		array[7] = r.Space;
		if (returnedSlot.HasValue)
		{
			BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(8), returnedSlot.Value);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(10), returnedItem);
		}
		array[^1] = r.Context;
		return array;
	}
}
