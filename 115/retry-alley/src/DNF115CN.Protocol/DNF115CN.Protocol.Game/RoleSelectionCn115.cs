using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class RoleSelectionCn115
{
	public sealed record Body(byte[] Prefix, byte[][] Privileges, uint Currency, byte[] FirstSlots, byte[] Context, byte FlagsPrefix, byte[] TutorialFlags, byte[] Options, byte[][] LastSlots, byte ExtensionPrefix, byte[][] Extensions);

	public static byte[] BuildContext(byte[] fixedContext, IReadOnlyList<(ushort Id, uint Remaining)> additionalQuests, uint town)
	{
		if (fixedContext.Length != 24 || additionalQuests.Count > 65536 || additionalQuests.Any(delegate((ushort Id, uint Remaining) q)
		{
			var (num2, _) = q;
			return (num2 == 0 || num2 == ushort.MaxValue) ? true : false;
		}) || additionalQuests.Select(((ushort Id, uint Remaining) q) => q.Id).Distinct().Count() != additionalQuests.Count)
		{
			throw new ArgumentException("Invalid selection context");
		}
		byte[] array = new byte[24 + additionalQuests.Count * 6];
		BinaryPrimitives.WriteUInt32LittleEndian(array, (uint)additionalQuests.Count);
		for (int num = 0; num < additionalQuests.Count; num++)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(4 + num * 6), additionalQuests[num].Id);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6 + num * 6), additionalQuests[num].Remaining);
		}
		fixedContext.AsSpan(4, 20).CopyTo(array.AsSpan(4 + additionalQuests.Count * 6));
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(array.Length - 4), town);
		return array;
	}

	public static byte[] BuildQuestSlots(IReadOnlyList<(ushort Id, uint Remaining)> quests)
	{
		if (quests.Count > 30 || quests.Any(delegate((ushort Id, uint Remaining) q)
		{
			var (num2, _) = q;
			return (num2 == 0 || num2 == ushort.MaxValue) ? true : false;
		}) || quests.Select(((ushort Id, uint Remaining) q) => q.Id).Distinct().Count() != quests.Count)
		{
			throw new ArgumentException("Invalid active quest slots", "quests");
		}
		byte[] array = new byte[180];
		for (int num = 0; num < 30; num++)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num * 6), (num < quests.Count) ? quests[num].Id : ushort.MaxValue);
			if (num < quests.Count)
			{
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num * 6 + 2), quests[num].Remaining);
			}
		}
		return array;
	}

	public static Body Parse(byte[] plain)
	{
		int position = 0;
		byte[] array = Take(17);
		if (array[0] != 1)
		{
			throw new InvalidDataException("Only successful selection replies are supported");
		}
		byte[][] privileges = Rows(Take(1)[0], 9);
		uint currency = BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
		byte[] firstSlots = Take(180);
		byte[] array2 = Take(4);
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(array2);
		if (num > ((long)(plain.Length - position) - 20L) / 6)
		{
			throw new InvalidDataException("Truncated additional selection quests");
		}
		byte[] context = array2.Concat(Take(checked((int)num * 6 + 20))).ToArray();
		byte flagsPrefix = Take(1)[0];
		byte[] tutorialFlags = Take(Take(1)[0]);
		byte[] options = Take(7);
		byte[][] lastSlots = Rows(Take(1)[0], 6);
		byte extensionPrefix = Take(1)[0];
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
		if (num2 > 65536)
		{
			throw new InvalidDataException("Excessive selection extensions");
		}
		byte[][] extensions = Rows((int)num2, 6);
		if (position != plain.Length)
		{
			throw new InvalidDataException("Unexpected selection trailing bytes");
		}
		return new Body(array, privileges, currency, firstSlots, context, flagsPrefix, tutorialFlags, options, lastSlots, extensionPrefix, extensions);
		byte[][] Rows(int count, int width)
		{
			if (count > (plain.Length - position) / width)
			{
				throw new InvalidDataException("Excessive selection count");
			}
			byte[][] array3 = new byte[count][];
			for (int i = 0; i < count; i++)
			{
				array3[i] = Take(width);
			}
			return array3;
		}
		byte[] Take(int size)
		{
			if (size < 0 || size > plain.Length - position)
			{
				throw new InvalidDataException("Truncated selection reply");
			}
			byte[] result = plain.AsSpan(position, size).ToArray();
			position += size;
			return result;
		}
	}

	public static byte[] Build(Body body)
	{
		if (body.Prefix.Length != 17 || body.Prefix[0] != 1 || body.FirstSlots.Length != 180 || body.Context.Length < 24 || (body.Context.Length - 24) % 6 != 0 || BinaryPrimitives.ReadUInt32LittleEndian(body.Context) != (body.Context.Length - 24) / 6 || body.Options.Length != 7 || body.Privileges.Length > 255 || body.TutorialFlags.Length > 255 || body.LastSlots.Length > 255 || body.Extensions.Length > 65536)
		{
			throw new ArgumentException("Invalid selection field widths");
		}
		using MemoryStream memoryStream = new MemoryStream();
		BinaryWriter writer = new BinaryWriter(memoryStream);
		try
		{
			writer.Write(body.Prefix);
			writer.Write((byte)body.Privileges.Length);
			Rows(body.Privileges, 9);
			writer.Write(body.Currency);
			writer.Write(body.FirstSlots);
			writer.Write(body.Context);
			writer.Write(body.FlagsPrefix);
			writer.Write((byte)body.TutorialFlags.Length);
			writer.Write(body.TutorialFlags);
			writer.Write(body.Options);
			writer.Write((byte)body.LastSlots.Length);
			Rows(body.LastSlots, 6);
			writer.Write(body.ExtensionPrefix);
			writer.Write((uint)body.Extensions.Length);
			Rows(body.Extensions, 6);
			return memoryStream.ToArray();
		}
		finally
		{
			if (writer != null)
			{
				((IDisposable)writer).Dispose();
			}
		}
		void Rows(byte[][] rows, int size)
		{
			foreach (byte[] array in rows)
			{
				if (array.Length != size)
				{
					throw new ArgumentException("Invalid selection row width");
				}
				writer.Write(array);
			}
		}
	}
}
