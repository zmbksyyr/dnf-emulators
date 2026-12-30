using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class InventoryListCn115
{
	public sealed record Item(byte[] Core, byte[] Sockets, byte[] Auxiliary)
	{
		public uint AvatarSuffix { get; init; }

		public short Slot => BinaryPrimitives.ReadInt16LittleEndian(Core);

		public uint Id => BinaryPrimitives.ReadUInt32LittleEndian(Core.AsSpan(2));
	}

	public sealed record Body(byte Space, ushort Parameter, Item[] Items);

	public const int RowSize = 212;

	public static Body Parse(byte[] plain)
	{
		int cursor = 0;
		byte b = Take(1)[0];
		bool flag;
		switch (b)
		{
		case 0:
		case 1:
		case 7:
		case 36:
		case 44:
		case 45:
		case 47:
		case 48:
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (!flag)
		{
			throw new InvalidDataException("Unsupported inventory space");
		}
		flag = (uint)b <= 1u;
		ushort parameter = (ushort)(flag ? BinaryPrimitives.ReadUInt16LittleEndian(Take(2)) : 0);
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
		if (num > 4096 || (b == 45 && num > 50) || (b == 44 && num > 64))
		{
			throw new InvalidDataException("Excessive inventory count");
		}
		Item[] array = new Item[num];
		HashSet<short> hashSet = new HashSet<short>();
		for (int i = 0; i < num; i++)
		{
			byte[] core = Take(212);
			byte[] sockets = Array.Empty<byte>();
			byte[] auxiliary = Array.Empty<byte>();
			uint avatarSuffix = 0u;
			if (b == 1)
			{
				sockets = Blob();
				auxiliary = Blob();
				avatarSuffix = BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
			}
			Item item = new Item(core, sockets, auxiliary)
			{
				AvatarSuffix = avatarSuffix
			};
			if (item.Slot < 0 || (b == 45 && item.Slot >= 50) || (b == 44 && item.Slot >= 64) || !hashSet.Add(item.Slot))
			{
				throw new InvalidDataException("Invalid or duplicate inventory slot");
			}
			array[i] = item;
		}
		if (cursor != plain.Length)
		{
			throw new InvalidDataException("Unexpected inventory trailing bytes");
		}
		return new Body(b, parameter, array);
		byte[] Blob()
		{
			uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
			if (num2 > 65536)
			{
				throw new InvalidDataException("Excessive avatar extension");
			}
			return Take((int)num2);
		}
		byte[] Take(int count)
		{
			if (count < 0 || count > plain.Length - cursor)
			{
				throw new InvalidDataException("Truncated inventory");
			}
			byte[] result = plain.AsSpan(cursor, count).ToArray();
			cursor += count;
			return result;
		}
	}

	public static byte[] Build(Body body)
	{
		bool flag;
		switch (body.Space)
		{
		case 0:
		case 1:
		case 7:
		case 36:
		case 44:
		case 45:
		case 47:
		case 48:
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		bool flag2 = !flag || body.Items.Length > 4096;
		if (!flag2)
		{
			byte space = body.Space;
			bool flag3 = (uint)space <= 1u;
			flag2 = !flag3 && body.Parameter != 0;
		}
		if (flag2)
		{
			throw new ArgumentException("Unsupported inventory space or count");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(body.Space);
		byte space2 = body.Space;
		if ((uint)space2 <= 1u)
		{
			binaryWriter.Write(body.Parameter);
		}
		binaryWriter.Write(checked((ushort)body.Items.Length));
		Item[] items = body.Items;
		foreach (Item item in items)
		{
			if (item.Core.Length != 212 || item.Sockets.Length > 65536 || item.Auxiliary.Length > 65536 || (body.Space != 1 && (item.Sockets.Length != 0 || item.Auxiliary.Length != 0 || item.AvatarSuffix != 0)))
			{
				throw new ArgumentException("Invalid inventory row");
			}
			binaryWriter.Write(item.Core);
			if (body.Space == 1)
			{
				binaryWriter.Write((uint)item.Sockets.Length);
				binaryWriter.Write(item.Sockets);
				binaryWriter.Write((uint)item.Auxiliary.Length);
				binaryWriter.Write(item.Auxiliary);
				binaryWriter.Write(item.AvatarSuffix);
			}
		}
		byte[] array = memoryStream.ToArray();
		Parse(array);
		return array;
	}
}
