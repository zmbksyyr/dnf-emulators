using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class CustomOptionCubeCn115
{
	public sealed record Request(short SourceSlot, uint Action, byte Space, short Slot, byte Locks, byte OptionIndex = 0, ushort OptionId = 0);

	public static bool Handles(uint action)
	{
		if (action - 320 <= 1 || action == 340)
		{
			return true;
		}
		return false;
	}

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 80 || body[2] != 0 || body.Slice(3, 4).IndexOfAnyExcept((byte)0) >= 0 || body.Slice(19, 44).IndexOfAnyExcept((byte)0) >= 0 || BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(63)) != 1)
		{
			throw new InvalidDataException("Unsupported custom cube request extent");
		}
		short num = BinaryPrimitives.ReadInt16LittleEndian(body);
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(7));
		uint num3 = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(11));
		uint num4 = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(15));
		if (num < 0 || !Handles(num2))
		{
			throw new InvalidDataException("Unsupported custom cube action");
		}
		bool flag;
		if (num2 == 340)
		{
			uint num5 = num3 >> 16;
			ushort num6 = (ushort)num3;
			uint num7 = num4 >> 16;
			ushort num8 = (ushort)num4;
			flag = ((num5 == 0 || num5 == 3) ? true : false);
			if (!flag || num6 > 32767 || num7 > 3 || num8 == 0)
			{
				throw new InvalidDataException("Invalid selected custom option");
			}
			return new Request(num, num2, (byte)num5, (short)num6, 0, (byte)num7, num8);
		}
		uint num9 = (ushort)num3;
		int num10 = (int)(num3 >> 16);
		flag = num2 == 320 && num3 >= 9 && num3 <= 32767;
		if (flag)
		{
			bool flag2 = ((num4 == 0 || num4 == 3) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			num9 = num4;
			num10 = (int)num3;
			num4 = 0u;
		}
		flag = ((num9 == 0 || num9 == 3) ? true : false);
		if (!flag || num10 < 0 || num10 > 32767 || num4 > 15 || (num2 == 320 && num4 != 0))
		{
			throw new InvalidDataException("Invalid custom cube target or lock mask");
		}
		return new Request(num, num2, (byte)num9, (short)num10, (byte)num4, 0, 0);
	}

	public static EtcItemCn115.Request Envelope(Request r)
	{
		return new EtcItemCn115.Request(r.SourceSlot, 0, r.Action, r.Space, r.Slot);
	}

	public static byte[] Update(byte space, short slot, byte[] core)
	{
		bool flag = ((space == 0 || space == 3) ? true : false);
		if (!flag || slot < 0 || core.Length != 212)
		{
			throw new ArgumentException("Invalid custom option update");
		}
		byte[] array = new byte[216];
		array[0] = space;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), 1);
		core.CopyTo(array, 3);
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(3), slot);
		return array;
	}
}
