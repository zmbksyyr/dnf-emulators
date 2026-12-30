using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class CashShopCn115
{
	public sealed record SinglePurchase(uint Commodity, uint Quantity, byte Selection, byte[] Options);

	public sealed record PurchaseEntry(uint Commodity, uint Quantity, byte[] Selection, byte[] Options);

	public sealed record PurchaseCart(IReadOnlyList<PurchaseEntry> Entries, byte Flag = 0);

	public sealed record BalanceFields(uint First, uint Second, uint Third);

	public sealed record Bonus(uint Item, uint Quantity);

	public sealed record PurchaseResult(byte Flag, uint Category, uint Commodity, uint Requested, uint Delivered, uint Selection, IReadOnlyList<Bonus> Bonuses, uint Timestamp, uint Extra, uint Acknowledged, byte FinalFlag);

	public static byte[] BuildFailure(ushort error, uint commodity, uint quantity, ReadOnlySpan<byte> trailer)
	{
		bool flag = ((error == 4 || error == 11 || error == 25) ? true : false);
		if (!flag || trailer.Length != 5)
		{
			throw new InvalidDataException("Unverified purchase error layout");
		}
		byte[] array = new byte[32];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), uint.MaxValue);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8), commodity);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(12), quantity);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(20), uint.MaxValue);
		trailer.CopyTo(array.AsSpan(24));
		return array;
	}

	public static byte[] BuildSuccess(PurchaseResult result, ReadOnlySpan<byte> trailer)
	{
		if (result.Commodity == 0 || result.Requested == 0 || result.Delivered == 0 || result.Delivered > result.Requested || result.Acknowledged == 0 || result.Acknowledged > result.Requested || result.Bonuses.Count > 1024 || result.Bonuses.Any(delegate(Bonus b)
		{
			uint item = b.Item;
			return ((item == 0 || item == uint.MaxValue) ? true : false) || b.Quantity == 0;
		}) || trailer.Length != 5)
		{
			throw new InvalidDataException("Invalid purchase result");
		}
		int num = checked(37 + 8 * result.Bonuses.Count);
		byte[] array = new byte[(num + trailer.Length + 7) / 8 * 8];
		array[0] = 1;
		array[1] = result.Flag;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), result.Category);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), result.Commodity);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(10), result.Requested);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(14), result.Delivered);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(18), result.Selection);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(22), checked((ushort)result.Bonuses.Count));
		int num2 = 24;
		foreach (Bonus bonuse in result.Bonuses)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num2), bonuse.Item);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num2 + 4), bonuse.Quantity);
			num2 += 8;
		}
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num2), result.Timestamp);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num2 + 4), result.Extra);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num2 + 8), result.Acknowledged);
		array[num2 + 12] = result.FinalFlag;
		trailer.CopyTo(array.AsSpan(num));
		return array;
	}

	public static PurchaseCart ParseCart(ReadOnlySpan<byte> body)
	{
		if (body.Length < 8 || body[0] != 0 || body[1] != 0 || body[2] == 0)
		{
			throw new InvalidDataException("Invalid CN115 cart header");
		}
		byte b = body[2];
		int num = 4;
		PurchaseEntry[] array = new PurchaseEntry[b];
		for (int i = 0; i < b; i++)
		{
			int num2 = num;
			if (body.Length - num < 12)
			{
				throw new InvalidDataException("Truncated cart row");
			}
			num += 11;
			byte b2 = body[num++];
			num += b2 * 5;
			if (num >= body.Length)
			{
				throw new InvalidDataException("Truncated avatar choices");
			}
			byte b3 = body[num++];
			num += b3 * 8 + 44;
			if (num > body.Length)
			{
				throw new InvalidDataException("Truncated purchase options");
			}
			int num3 = num2;
			ReadOnlySpan<byte> readOnlySpan = body.Slice(num3, num - num3);
			uint num4 = BinaryPrimitives.ReadUInt32LittleEndian(readOnlySpan.Slice(3));
			uint num5 = BinaryPrimitives.ReadUInt32LittleEndian(readOnlySpan.Slice(7));
			if (num4 == 0 || num5 == 0)
			{
				throw new InvalidDataException("Invalid purchase identity or quantity");
			}
			array[i] = new PurchaseEntry(num4, num5, readOnlySpan.Slice(0, 3).ToArray(), readOnlySpan.Slice(11).ToArray());
		}
		if (body.Length != (num + 7) / 8 * 8)
		{
			throw new InvalidDataException("Invalid CN115 cart length");
		}
		ReadOnlySpan<byte> readOnlySpan2 = body.Slice(num);
		for (int num3 = 0; num3 < readOnlySpan2.Length; num3++)
		{
			if (readOnlySpan2[num3] != 0)
			{
				throw new InvalidDataException("Unverified CN115 cart trailer");
			}
		}
		return new PurchaseCart(array, body[3]);
	}

	public static SinglePurchase ParseSinglePurchase(ReadOnlySpan<byte> body)
	{
		if (ParseCart(body).Entries.Count != 1 || !body.Slice(0, 6).SequenceEqual(new byte[6] { 0, 0, 1, 0, 0, 0 }))
		{
			throw new InvalidDataException("Unverified CN115 cart layout");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(7));
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(11));
		if (num == 0 || num2 == 0)
		{
			throw new InvalidDataException("Invalid purchase identity or quantity");
		}
		return new SinglePurchase(num, num2, body[6], body.Slice(15).ToArray());
	}

	public static BalanceFields ReadBalance(ReadOnlySpan<byte> body)
	{
		if (body.Length != 24 || body[0] != 1)
		{
			throw new InvalidDataException("Invalid N53 layout");
		}
		return new BalanceFields(BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(9)));
	}

	public static byte[] BuildBalance(BalanceFields fields, ReadOnlySpan<byte> template)
	{
		ReadBalance(template);
		byte[] array = template.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1), fields.First);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(5), fields.Second);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(9), fields.Third);
		return array;
	}

	public static byte[] BuildSingleSuccess(uint commodity, uint quantity, uint category, ReadOnlySpan<byte> template)
	{
		if (template.Length != 48 || template[0] != 1 || template[1] != 0 || quantity == 0 || commodity == 0)
		{
			throw new InvalidDataException("Invalid single-purchase success template");
		}
		byte[] array = template.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), category);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), commodity);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(10), quantity);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(14), quantity);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(32), quantity);
		return array;
	}
}
