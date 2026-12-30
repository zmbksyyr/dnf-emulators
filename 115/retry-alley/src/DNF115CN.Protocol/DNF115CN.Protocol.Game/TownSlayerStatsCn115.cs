using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class TownSlayerStatsCn115
{
	public sealed record SkillPage(byte[][] Skills, byte[] Extra);

	public sealed record Body(byte Server, byte Channel, byte[] State, ushort Key, ulong Experience, byte[] Combat, byte ExtraEquipment, byte[][] Equipment, byte[] Middle, byte[] Values, byte SkillPageIndex, SkillPage[] Pages, byte Creature, byte[][] Modifiers, byte[] Footer);

	public static Body Parse(byte[] plain, Func<uint, TownEquipmentCn115.Shape>? classify = null)
	{
		int cursor = 0;
		byte[] array = Take(5);
		if (array[0] != 1 || BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(1)) != 1)
		{
			throw new InvalidDataException("Expected single mode1 entity");
		}
		byte[] state = Take(252);
		ushort key = BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
		ulong experience = BinaryPrimitives.ReadUInt64LittleEndian(Take(8));
		if (BinaryPrimitives.ReadUInt32LittleEndian(Take(4)) != 87)
		{
			throw new InvalidDataException("Unsupported combat block");
		}
		byte[] combat = Take(87);
		byte extraEquipment = Take(1)[0];
		byte count = Take(1)[0];
		TownEquipmentCn115.Collection collection = TownEquipmentCn115.Parse(plain.AsSpan(cursor).ToArray(), count, classify ?? ((Func<uint, TownEquipmentCn115.Shape>)((uint _) => TownEquipmentCn115.Shape.Ordinary)));
		Take(collection.Consumed);
		byte[][] equipment = collection.Items.Select((TownEquipmentCn115.Item item) => TownEquipmentCn115.Build(new TownEquipmentCn115.Item[1] { item })).ToArray();
		byte[] array2 = Take(25);
		// Restricted name-tag representation: item u32, modifier count u8,
		// expiry u64, then twelve reserved bytes. Variable modifiers stay unsupported.
		if (array2[4] != 0 || ((ReadOnlySpan<byte>)array2.AsSpan(13)).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Unsupported auxiliary equipment");
		}
		byte[] values = Take(8);
		byte skillPageIndex = Take(1)[0];
		SkillPage[] array3 = new SkillPage[2];
		for (int num = 0; num < array3.Length; num++)
		{
			array3[num] = new SkillPage(Rows(3), Take(53));
		}
		byte creature = Take(1)[0];
		byte[][] modifiers = Rows(8);
		byte[] footer = Take(19);
		if (cursor != plain.Length)
		{
			throw new InvalidDataException("Unsupported variable stats footer");
		}
		return new Body(array[3], array[4], state, key, experience, combat, extraEquipment, equipment, array2, values, skillPageIndex, array3, creature, modifiers, footer);
		byte[][] Rows(int width)
		{
			byte b = Take(1)[0];
			byte[][] array4 = new byte[b][];
			for (int i = 0; i < b; i++)
			{
				array4[i] = Take(width);
			}
			return array4;
		}
		byte[] Take(int size)
		{
			if (size < 0 || size > plain.Length - cursor)
			{
				throw new InvalidDataException("Truncated Slayer stats");
			}
			byte[] result = plain.AsSpan(cursor, size).ToArray();
			cursor += size;
			return result;
		}
	}

	public static byte[] Build(Body body, Func<uint, TownEquipmentCn115.Shape>? classify = null)
	{
		if (body.State.Length != 252 || body.Combat.Length != 87 || body.Middle.Length != 25 || body.Values.Length != 8 || body.Pages.Length != 2 || body.Footer.Length != 19)
		{
			throw new ArgumentException("Invalid restricted Slayer stats fields");
		}
		using MemoryStream memoryStream = new MemoryStream();
		BinaryWriter writer = new BinaryWriter(memoryStream);
		try
		{
			writer.Write((byte)1);
			writer.Write((ushort)1);
			writer.Write(body.Server);
			writer.Write(body.Channel);
			writer.Write(body.State);
			writer.Write(body.Key);
			writer.Write(body.Experience);
			writer.Write((uint)body.Combat.Length);
			writer.Write(body.Combat);
			writer.Write(body.ExtraEquipment);
			if (body.Equipment.Length > 255)
			{
				throw new ArgumentException("Excessive equipment rows");
			}
			writer.Write((byte)body.Equipment.Length);
			HashSet<byte> hashSet = new HashSet<byte>();
			byte[][] equipment = body.Equipment;
			foreach (byte[] array in equipment)
			{
				TownEquipmentCn115.Collection collection = TownEquipmentCn115.Parse(array, 1, classify ?? ((Func<uint, TownEquipmentCn115.Shape>)((uint _) => TownEquipmentCn115.Shape.Ordinary)));
				if (collection.Consumed != array.Length || !hashSet.Add(collection.Items[0].Slot))
				{
					throw new ArgumentException("Invalid equipment boundaries or repeated slot");
				}
				writer.Write(array);
			}
			writer.Write(body.Middle);
			writer.Write(body.Values);
			writer.Write(body.SkillPageIndex);
			SkillPage[] pages = body.Pages;
			foreach (SkillPage skillPage in pages)
			{
				if (skillPage.Extra.Length != 53)
				{
					throw new ArgumentException("Invalid skill page extension");
				}
				Rows(skillPage.Skills, 3);
				writer.Write(skillPage.Extra);
			}
			writer.Write(body.Creature);
			Rows(body.Modifiers, 8);
			writer.Write(body.Footer);
			return memoryStream.ToArray();
		}
		finally
		{
			if (writer != null)
			{
				((IDisposable)writer).Dispose();
			}
		}
		void Rows(byte[][] rows, int width)
		{
			if (rows.Length > 255)
			{
				throw new ArgumentException("Excessive stats rows");
			}
			writer.Write((byte)rows.Length);
			foreach (byte[] array2 in rows)
			{
				if (array2.Length != width)
				{
					throw new ArgumentException("Invalid stats row width");
				}
				writer.Write(array2);
			}
		}
	}
}
