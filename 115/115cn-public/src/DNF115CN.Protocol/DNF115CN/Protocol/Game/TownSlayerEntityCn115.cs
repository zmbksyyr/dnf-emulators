using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class TownSlayerEntityCn115
{
	public sealed record Equipment(byte Slot, uint ItemId, byte[] Data, byte[] Tail);

	public sealed record Body(byte Server, byte Channel, byte[] State, ushort Key, byte[] Name, byte[] Appearance, Equipment[] Items, byte[] Tail);

	public const int StateSize = 164;

	public const int TailSize = 261;

	public static Body Parse(byte[] plain)
	{
		int cursor = 0;
		byte[] array = Take(5);
		if (array[0] != 0 || BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(1)) != 1)
		{
			throw new InvalidDataException("Expected single mode0 entity");
		}
		byte[] state = Take(164);
		ushort key = BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
		byte[] array2 = Blob(12);
		byte[] array3 = Take(5);
		bool flag = array2.Length == 0 || array3[0] > 17;
		if (!flag)
		{
			byte b = array3[2];
			bool flag2 = ((b < 1 || b > 115) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid CN115 job or level in configured entity form");
		}
		Equipment[] array4 = new Equipment[Take(1)[0]];
		for (int i = 0; i < array4.Length; i++)
		{
			byte slot = Take(1)[0];
			uint itemId = BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
			array4[i] = new Equipment(slot, itemId, Blob(65536), Take(26));
		}
		byte[] array5 = Take(plain.Length - cursor);
		CreatureWorldCn115.Read(array5);
		if (cursor != plain.Length)
		{
			throw new InvalidDataException("Unrecognized Slayer entity tail");
		}
		return new Body(array[3], array[4], state, key, array2, array3, array4, array5);
		byte[] Blob(int maximum)
		{
			uint num = BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
			if (num > maximum)
			{
				throw new InvalidDataException("Excessive entity field length");
			}
			return Take((int)num);
		}
		byte[] Take(int count)
		{
			if (count < 0 || count > plain.Length - cursor)
			{
				throw new InvalidDataException("Truncated Slayer entity");
			}
			byte[] result = plain.AsSpan(cursor, count).ToArray();
			cursor += count;
			return result;
		}
	}

	public static byte[] Build(Body body)
	{
		bool flag = body.State.Length != 164;
		if (!flag)
		{
			int num = body.Name.Length;
			bool flag2 = ((num < 1 || num > 12) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag || body.Appearance.Length != 5 || body.Appearance[0] > 17;
		if (!flag3)
		{
			byte b = body.Appearance[2];
			bool flag2 = ((b < 1 || b > 115) ? true : false);
			flag3 = flag2;
		}
		if (flag3 || body.Items.Length > 255)
		{
			throw new ArgumentException("Invalid Slayer entity fields");
		}
		CreatureWorldCn115.Read(body.Tail);
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)0);
		binaryWriter.Write((ushort)1);
		binaryWriter.Write(body.Server);
		binaryWriter.Write(body.Channel);
		binaryWriter.Write(body.State);
		binaryWriter.Write(body.Key);
		binaryWriter.Write((uint)body.Name.Length);
		binaryWriter.Write(body.Name);
		binaryWriter.Write(body.Appearance);
		binaryWriter.Write((byte)body.Items.Length);
		Equipment[] items = body.Items;
		foreach (Equipment equipment in items)
		{
			if (equipment.Data.Length > 65536 || equipment.Tail.Length != 26)
			{
				throw new ArgumentException("Invalid entity equipment");
			}
			binaryWriter.Write(equipment.Slot);
			binaryWriter.Write(equipment.ItemId);
			binaryWriter.Write((uint)equipment.Data.Length);
			binaryWriter.Write(equipment.Data);
			binaryWriter.Write(equipment.Tail);
		}
		binaryWriter.Write(body.Tail);
		return memoryStream.ToArray();
	}
}
