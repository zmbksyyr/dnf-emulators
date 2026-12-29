using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class WeiyangCraftCn115
{
	public sealed record Compound(byte Prefix, byte CostMode, int FirstSlot, uint FirstItem, int SecondSlot, uint SecondItem, int MaterialSlot);

	public sealed record CompassFusion(byte Prefix, int Slot, uint Item, int MaterialSlot, int UnverifiedTail);

	public sealed record Result(int Error, int Slot);

	public sealed record Sealing(byte Prefix, int Slot, uint Item, int MaterialSlot);

	public readonly record struct CompassInput(int Slot, uint Item);

	public sealed record CompassCompound(byte Prefix, CompassInput First, CompassInput Second, CompassInput Third, CompassInput Fourth);

	public sealed record CompassFunding(byte Prefix, int UnverifiedValue);

	public sealed record FundingResult(bool Accepted, ushort Error);

	public const ushort CompoundOp = 1784;

	public const ushort CompassFusionOp = 1824;

	public const ushort SealingOp = 1785;

	public const ushort CompassCompoundOp = 1823;

	public const ushort CompassFundingOp = 1892;

	public static Compound ParseCompound(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		bool flag = ((length == 22 || length == 24) ? true : false);
		if (!flag || body[1] > 1)
		{
			throw new InvalidDataException("Invalid Weiyang compound request");
		}
		return new Compound(body[0], body[1], BinaryPrimitives.ReadInt32LittleEndian(body.Slice(2)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(6)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(10)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(14)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(18)));
	}

	public static byte[] BuildCompound(Compound value)
	{
		byte[] array = new byte[22]
		{
			value.Prefix, value.CostMode, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0
		};
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(2), value.FirstSlot);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), value.FirstItem);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(10), value.SecondSlot);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(14), value.SecondItem);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(18), value.MaterialSlot);
		ParseCompound(array);
		return array;
	}

	public static CompassFusion ParseCompassFusion(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if ((length != 17 && length != 32) || 1 == 0)
		{
			throw new InvalidDataException("Invalid Weiyang compass fusion request");
		}
		return new CompassFusion(body[0], BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(9)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(13)));
	}

	public static byte[] BuildCompassFusion(CompassFusion value)
	{
		byte[] array = new byte[17]
		{
			value.Prefix, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0, 0
		};
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(1), value.Slot);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(5), value.Item);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(9), value.MaterialSlot);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(13), value.UnverifiedTail);
		return array;
	}

	public static Result ParseResult(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		bool flag = ((length == 9 || length == 16) ? true : false);
		if (!flag || body[0] != 1)
		{
			throw new InvalidDataException("Invalid Weiyang craft result");
		}
		return new Result(BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(5)));
	}

	public static byte[] BuildResult(Result result)
	{
		byte[] array = new byte[9] { 1, 0, 0, 0, 0, 0, 0, 0, 0 };
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(1), result.Error);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(5), result.Slot);
		return array;
	}

	public static Sealing ParseSealing(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if ((length != 13 && length != 16) || 1 == 0)
		{
			throw new InvalidDataException("Invalid Weiyang sealing request");
		}
		return new Sealing(body[0], BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(9)));
	}

	public static byte[] BuildSealing(Sealing value)
	{
		byte[] array = new byte[13]
		{
			value.Prefix, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0
		};
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(1), value.Slot);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(5), value.Item);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(9), value.MaterialSlot);
		return array;
	}

	public static CompassCompound ParseCompassCompound(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if ((length != 33 && length != 48) || 1 == 0)
		{
			throw new InvalidDataException("Invalid Weiyang compass compound request");
		}
		return new CompassCompound(body[0], ReadCompass(body.Slice(1)), ReadCompass(body.Slice(9)), ReadCompass(body.Slice(17)), ReadCompass(body.Slice(25)));
	}

	private static CompassInput ReadCompass(ReadOnlySpan<byte> body)
	{
		return new CompassInput(BinaryPrimitives.ReadInt32LittleEndian(body), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4)));
	}

	public static byte[] BuildCompassCompound(CompassCompound value)
	{
		byte[] array = new byte[33];
		array[0] = value.Prefix;
		WriteCompass(array.AsSpan(1), value.First);
		WriteCompass(array.AsSpan(9), value.Second);
		WriteCompass(array.AsSpan(17), value.Third);
		WriteCompass(array.AsSpan(25), value.Fourth);
		return array;
	}

	private static void WriteCompass(Span<byte> body, CompassInput value)
	{
		BinaryPrimitives.WriteInt32LittleEndian(body, value.Slot);
		BinaryPrimitives.WriteUInt32LittleEndian(body.Slice(4), value.Item);
	}

	public static CompassFunding ParseCompassFunding(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if ((length != 5 && length != 16) || 1 == 0)
		{
			throw new InvalidDataException("Invalid Weiyang compass funding request");
		}
		return new CompassFunding(body[0], BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1)));
	}

	public static byte[] BuildCompassFunding(CompassFunding value)
	{
		byte[] array = new byte[5] { value.Prefix, 0, 0, 0, 0 };
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(1), value.UnverifiedValue);
		return array;
	}

	public static FundingResult ParseFundingResult(ReadOnlySpan<byte> body)
	{
		bool flag = body.Length == 0 || body[0] > 1;
		if (!flag)
		{
			bool flag3;
			if (body[0] == 1)
			{
				int length = body.Length;
				bool flag2 = ((length == 1 || length == 16) ? true : false);
				flag3 = !flag2;
			}
			else
			{
				int length = body.Length;
				bool flag2 = ((length == 3 || length == 16) ? true : false);
				flag3 = !flag2;
			}
			flag = flag3;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid Weiyang compass funding result");
		}
		if (body[0] != 1)
		{
			return new FundingResult(Accepted: false, BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(1)));
		}
		return new FundingResult(Accepted: true, 0);
	}

	public static byte[] BuildFundingResult(FundingResult value)
	{
		if (value.Accepted)
		{
			if (value.Error != 0)
			{
				throw new InvalidDataException("Accepted funding result has a common error");
			}
			return new byte[1] { 1 };
		}
		byte[] array = new byte[3];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), value.Error);
		return array;
	}

	public static byte[] Update(byte space, short slot, ReadOnlySpan<byte> core)
	{
		bool flag = ((space == 0 || (uint)(space - 47) <= 1u) ? true : false);
		if (!flag || slot < 0 || core.Length != 212)
		{
			throw new ArgumentException("Invalid craft delta");
		}
		byte[] array = new byte[216];
		array[0] = space;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), 1);
		core.CopyTo(array.AsSpan(3));
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(3), slot);
		return array;
	}

	public static byte[] Failure(ushort error)
	{
		byte[] array = new byte[16];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		return array;
	}
}
