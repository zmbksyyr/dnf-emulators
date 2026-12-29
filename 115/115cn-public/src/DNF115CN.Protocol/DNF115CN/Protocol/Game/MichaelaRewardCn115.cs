using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class MichaelaRewardCn115
{
	public sealed record Snapshot(byte Category, int NativeValue, RaidRewardCn115.Member[] Members, int ConsumedBytes);

	private ref struct Reader(ReadOnlySpan<byte> body)
	{
		private readonly ReadOnlySpan<byte> data = body;

		public int Position = 0;

		public ReadOnlySpan<byte> Take(int length)
		{
			if (length < 0 || length > data.Length - Position)
			{
				throw Bad("Truncated reward body");
			}
			ReadOnlySpan<byte> result = data.Slice(Position, length);
			Position += length;
			return result;
		}

		public byte Byte()
		{
			return Take(1)[0];
		}

		public ushort U16()
		{
			return BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
		}

		public uint U32()
		{
			return BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
		}

		public int I32()
		{
			return BinaryPrimitives.ReadInt32LittleEndian(Take(4));
		}
	}

	public static Snapshot Decode(ReadOnlySpan<byte> body)
	{
		Reader reader = new Reader(body);
		byte b = reader.Byte();
		int nativeValue = reader.I32();
		int num = reader.Byte();
		if (b > 13)
		{
			throw Bad("Unverified reward category");
		}
		RaidRewardCn115.Member[] array = new RaidRewardCn115.Member[num];
		HashSet<ushort> hashSet = new HashSet<ushort>();
		for (int i = 0; i < num; i++)
		{
			ushort num2 = reader.U16();
			byte nativeFlag = reader.Byte();
			uint num3 = reader.U32();
			if (num3 > 255 || !hashSet.Add(num2))
			{
				throw Bad("Invalid compact member name or duplicate actor");
			}
			byte[] array2 = reader.Take((int)num3).ToArray();
			if (((ReadOnlySpan<byte>)array2).Contains((byte)0))
			{
				throw Bad("Embedded name terminator");
			}
			byte card = reader.Byte();
			int num4 = reader.Byte();
			RaidRewardCn115.Item[] array3 = new RaidRewardCn115.Item[num4];
			for (int j = 0; j < num4; j++)
			{
				byte listType = reader.Byte();
				uint num5 = reader.U32();
				ushort num6 = reader.U16();
				byte special = reader.Byte();
				uint value = reader.U32();
				int upgrade = reader.I32();
				byte[] extension = reader.Take(21).ToArray();
				bool flag = ((num5 == 0 || num5 == uint.MaxValue) ? true : false);
				if (flag || num6 == 0)
				{
					throw Bad("Invalid compact reward item");
				}
				array3[j] = new RaidRewardCn115.Item(listType, num5, num6, special, value, upgrade, extension);
			}
			array[i] = new RaidRewardCn115.Member(num2, nativeFlag, array2, card, array3);
		}
		return new Snapshot(b, nativeValue, array, reader.Position);
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("CN Michaela reward: " + reason);
	}
}
