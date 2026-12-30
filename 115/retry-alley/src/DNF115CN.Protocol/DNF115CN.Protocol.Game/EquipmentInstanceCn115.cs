using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class EquipmentInstanceCn115
{
	public static byte[] RestoreTransmittedFields(TownEquipmentCn115.Item item)
	{
		if (item.Prefix.Length != 40 || item.State.Length != 151 || item.Extra.Length != 4 || item.Chronicles.Length > 2)
		{
			throw new InvalidDataException("Invalid worn instance geometry");
		}
		byte[] core = new byte[212];
		BinaryPrimitives.WriteInt16LittleEndian(core, item.Slot);
		item.Prefix.AsSpan(1, 11).CopyTo(core.AsSpan(2));
		item.Prefix.AsSpan(12, 2).CopyTo(core.AsSpan(121));
		item.Prefix.AsSpan(14, 10).CopyTo(core.AsSpan(175));
		item.Prefix.AsSpan(32, 8).CopyTo(core.AsSpan(14));
		item.Extra.CopyTo(core, 56);
		core[39] = checked((byte)item.Chronicles.Length);
		for (int i = 0; i < item.Chronicles.Length; i++)
		{
			byte[] array = item.Chronicles[i];
			if (array.Length != 8)
			{
				throw new InvalidDataException("Invalid worn chronicle");
			}
			array.AsSpan(0, 4).CopyTo(core.AsSpan(40 + i * 4));
			for (int j = 0; j < 4; j++)
			{
				core[48 + j * 2 + i] = array[4 + j];
			}
		}
		int cursor = 0;
		Copy(69, 2);
		cursor++;
		Copy(87, 6);
		cursor++;
		Copy(94, 3);
		Blob(97, 4);
		Blob(101, 8);
		Copy(109, 1);
		Blob(114, 5);
		Blob(119, 1);
		Blob(120, 1);
		Blob(123, 1);
		Copy(124, 4);
		Blob(144, 4);
		Blob(148, 5);
		Copy(153, 1);
		Blob(154, 21);
		Copy(185, 1);
		Blob(187, 1);
		Blob(188, 3);
		Copy(191, 1);
		Blob(192, 4);
		Copy(196, 2);
		Copy(198, 4);
		Blob(202, 1);
		Copy(203, 1);
		Blob(204, 4);
		Copy(208, 4);
		MagicSealCn115.Option[] array2 = item.RandomOptions ?? Array.Empty<MagicSealCn115.Option>();
		if (array2.Length != 0)
		{
			core = MagicSealCn115.Apply(core, array2);
			byte[] randomTail = item.RandomTail;
			if (randomTail != null)
			{
				if (randomTail.Length < 2 || randomTail.Length != ((randomTail[1] == byte.MaxValue) ? 2 : 6))
				{
					throw new InvalidDataException("Invalid worn random tail");
				}
				randomTail.CopyTo(core, 81);
			}
		}
		return core;
		void Blob(int offset, int size)
		{
			if (BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(cursor)) != size)
			{
				throw new InvalidDataException("Unexpected worn extension length");
			}
			cursor += 4;
			Copy(offset, size);
		}
		void Copy(int offset, int size)
		{
			item.State.AsSpan(cursor, size).CopyTo(core.AsSpan(offset));
			cursor += size;
		}
	}

	public static byte[][] ProjectChronicles(byte[] core)
	{
		if (core.Length != 212 || core[39] > 2)
		{
			throw new InvalidDataException("Invalid chronicle option count");
		}
		byte[][] array = new byte[core[39]][];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = new byte[8];
			core.AsSpan(40 + i * 4, 4).CopyTo(array[i]);
			for (int j = 0; j < 4; j++)
			{
				array[i][4 + j] = core[48 + j * 2 + i];
			}
		}
		return array;
	}

	public static void ProjectPrefix(ReadOnlySpan<byte> core, Span<byte> prefix)
	{
		if (core.Length != 212 || prefix.Length != 40)
		{
			throw new ArgumentException("Invalid equipment instance projection");
		}
		core.Slice(2, 11).CopyTo(prefix.Slice(1));
		core.Slice(121, 2).CopyTo(prefix.Slice(12));
		core.Slice(175, 10).CopyTo(prefix.Slice(14));
		EquipmentEnhancementCn115.ProjectWorn(core, prefix);
	}

	public static byte[] ProjectState(byte[] core, byte[] template)
	{
		if (core.Length != 212 || template.Length != 151)
		{
			throw new ArgumentException("Invalid equipment instance state");
		}
		byte[] result = new byte[151];
		int cursor = 0;
		Copy(69, 2);
		cursor++;
		Copy(87, 6);
		result[cursor++] = template[9];
		Copy(94, 3);
		Blob(97, 4);
		Blob(101, 8);
		Copy(109, 1);
		Blob(114, 5);
		Blob(119, 1);
		Blob(120, 1);
		Blob(123, 1);
		Copy(124, 4);
		Blob(144, 4);
		Blob(148, 5);
		Copy(153, 1);
		Blob(154, 21);
		Copy(185, 1);
		Blob(187, 1);
		Blob(188, 3);
		Copy(191, 1);
		Blob(192, 4);
		Copy(196, 2);
		Copy(198, 4);
		Blob(202, 1);
		Copy(203, 1);
		Blob(204, 4);
		Copy(208, 4);
		if (cursor != result.Length)
		{
			throw new InvalidOperationException("Invalid equipment field layout");
		}
		return result;
		void Blob(int offset, int size)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(cursor), (uint)size);
			cursor += 4;
			Copy(offset, size);
		}
		void Copy(int offset, int size)
		{
			core.AsSpan(offset, size).CopyTo(result.AsSpan(cursor));
			cursor += size;
		}
	}
}
