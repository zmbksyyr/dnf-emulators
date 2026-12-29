using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class SkinStorageCn115
{
	public sealed record OwnershipEntry(uint Id, uint ExpiresAt = 0);
	public sealed record Selection(uint Category, uint Context, uint[] Ids);

	public const ushort SelectCommand = 1565;

	public const ushort OwnedNotification = 1545;

	public const ushort SelectedNotification = 1546;

	public const int SelectionBytes = 88;

	public static Selection Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 88)
		{
			throw new InvalidDataException("Skin selection must contain twenty ID slots");
		}
		uint[] array = new uint[20];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(8 + i * 4));
		}
		return new Selection(BinaryPrimitives.ReadUInt32LittleEndian(body), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4)), array);
	}

	public static byte[] Selected(uint category, IReadOnlyList<uint> ids, ReadOnlySpan<byte> trailer)
	{
		int num = Width(category);
		if (ids.Count != num && !(category == 0 && ids.Count == 3))
		{
			throw new ArgumentException("Wrong skin selection width");
		}
		if (category == 1)
		{
			uint[] array = (from id in ids.Skip(10)
				where id != 0
				select id).ToArray();
			uint[] array2 = (from id in ids.Take(10)
				where id != 0
				select id).ToArray();
			byte[] array3 = Allocate(5 + 4 * (array.Length + array2.Length), trailer);
			array3[0] = 1;
			int num2 = 1;
			uint[][] array4 = new uint[2][] { array, array2 };
			foreach (uint[] array5 in array4)
			{
				BinaryPrimitives.WriteUInt16LittleEndian(array3.AsSpan(num2), checked((ushort)array5.Length));
				num2 += 2;
				uint[] array6 = array5;
				foreach (uint value in array6)
				{
					BinaryPrimitives.WriteUInt32LittleEndian(array3.AsSpan(num2), value);
					num2 += 4;
				}
			}
			return array3;
		}
		if (category == 0)
		{
			uint[] raidFrames = ids.Skip(3).Where(id => id != 0).ToArray();
			byte[] result = Allocate(15 + raidFrames.Length * 4, trailer);
			for (int i = 0; i < 3; i++)
				BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(1 + i * 4), ids[i]);
			BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(13), checked((ushort)raidFrames.Length));
			for (int i = 0; i < raidFrames.Length; i++)
				BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(15 + i * 4), raidFrames[i]);
			return result;
		}
		byte[] array7 = Allocate(1 + 4 * num + ((category == 0) ? 2 : 0), trailer);
		array7[0] = checked((byte)category);
		for (int num5 = 0; num5 < num; num5++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array7.AsSpan(1 + num5 * 4), ids[num5]);
		}
		return array7;
	}

	public static byte[] Owned(byte page, IReadOnlyList<uint> character, IReadOnlyList<uint> account, ReadOnlySpan<byte> trailer)
	{
		return Owned(page, character.Select(id => new OwnershipEntry(id)).ToArray(),
			account.Select(id => new OwnershipEntry(id)).ToArray(), trailer);
	}

	public static byte[] Owned(byte page, IReadOnlyList<OwnershipEntry> character, IReadOnlyList<OwnershipEntry> account, ReadOnlySpan<byte> trailer)
	{
		if (page > 9 || character.Count > ushort.MaxValue || account.Count > ushort.MaxValue
			|| character.Concat(account).Any(entry => entry.Id is 0 or uint.MaxValue)
			|| character.Select(entry => entry.Id).Distinct().Count() != character.Count
			|| account.Select(entry => entry.Id).Distinct().Count() != account.Count
			|| (page == 4 && character.Any(entry => entry.ExpiresAt != 0)))
		{
			throw new ArgumentException("Invalid permanent skin page");
		}
		int characterWidth = page == 4 ? 4 : 8;
		byte[] array = Allocate(5 + characterWidth * character.Count + 8 * account.Count, trailer);
		array[0] = page;
		int num = 1;
		IReadOnlyList<OwnershipEntry>[] array2 = new IReadOnlyList<OwnershipEntry>[2] { character, account };
		for (int scope = 0; scope < array2.Length; scope++)
		{
			IReadOnlyList<OwnershipEntry> readOnlyList = array2[scope];
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num), checked((ushort)readOnlyList.Count));
			num += 2;
			foreach (OwnershipEntry item in readOnlyList)
			{
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num), item.Id);
				num += 4;
				if (scope == 1 || characterWidth == 8)
				{
					BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num), item.ExpiresAt);
					num += 4;
				}
			}
		}
		return array;
	}

	public static byte[] Acknowledge(Selection request, ReadOnlySpan<byte> trailer)
	{
		if (request.Ids.Length != 20)
		{
			throw new ArgumentException("Expected twenty selection slots");
		}
		byte[] array = Allocate(89, trailer);
		array[0] = 1;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1), request.Category);
		for (int i = 0; i < 20; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(9 + i * 4), request.Ids[i]);
		}
		return array;
	}

	public static int Width(uint category)
	{
		switch (category)
		{
		case 0u:
			return 20;
		case 1u:
			return 20;
		case 2u:
		case 4u:
		case 6u:
		case 7u:
		case 8u:
			return 1;
		case 3u:
			return 4;
		default:
			throw new InvalidDataException("Skin category is not implemented");
		}
	}

	private static byte[] Allocate(int semantic, ReadOnlySpan<byte> trailer)
	{
		if (trailer.Length != 5)
		{
			throw new ArgumentException("Expected five opaque trailer bytes");
		}
		byte[] array = new byte[(semantic + trailer.Length + 7) & -8];
		trailer.CopyTo(array.AsSpan(semantic));
		return array;
	}
}
