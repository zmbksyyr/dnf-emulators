using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class RubyCurseCn115
{
	public const ushort CharacterInfo = 1728;

	public const ushort Clear = 1729;

	public const ushort AccountInfo = 1730;

	public const ushort Claim = 1720;

	public const ushort Compound = 1876;

	public const int BoxCapacity = 100;

	public const int ClaimCapacity = 5;

	public static byte[] Character(int completedFloor, ReadOnlySpan<byte> reserved)
	{
		if (completedFloor < 0 || reserved.Length != 8)
		{
			throw new ArgumentException("Invalid Ruby character fields");
		}
		byte[] array = new byte[12];
		BinaryPrimitives.WriteInt32LittleEndian(array, completedFloor);
		reserved.CopyTo(array.AsSpan(4));
		return array;
	}

	public static byte[] Cleared(bool finished, int hiddenDungeon, byte nextFloorBase)
	{
		if (hiddenDungeon < 0)
		{
			throw new ArgumentOutOfRangeException("hiddenDungeon");
		}
		byte[] array = new byte[6]
		{
			finished ? ((byte)1) : ((byte)0),
			0,
			0,
			0,
			0,
			0
		};
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(1), hiddenDungeon);
		array[5] = nextFloorBase;
		return array;
	}

	public static byte[] Account(IReadOnlyList<int> boxes, IReadOnlyList<int> claimed, byte refresh, int reservedAccountValue)
	{
		if (boxes.Count > 100 || claimed.Count > 5 || boxes.Any((int i) => i != -1 && i <= 0) || claimed.Any((int i) => i <= 0))
		{
			throw new ArgumentException("Invalid Ruby account item list");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(boxes.Count);
		foreach (int box in boxes)
		{
			binaryWriter.Write(box);
		}
		binaryWriter.Write(claimed.Count);
		foreach (int item in claimed)
		{
			binaryWriter.Write(item);
		}
		binaryWriter.Write(refresh);
		binaryWriter.Write(checked((byte)claimed.Count));
		binaryWriter.Write(reservedAccountValue);
		return memoryStream.ToArray();
	}

	public static int[] ParseClaim(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if ((length != 20 && length != 32) || 1 == 0)
		{
			throw new InvalidDataException("Invalid Ruby claim extent");
		}
		List<int> list = new List<int>();
		for (int i = 0; i < 5; i++)
		{
			int num = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(i * 4));
			if (num < -1 || num >= 100 || (num >= 0 && list.Contains(num)))
			{
				throw new InvalidDataException("Invalid Ruby claim slot");
			}
			if (num >= 0)
			{
				list.Add(num);
			}
		}
		return list.ToArray();
	}

	public static int[] ParseCompound(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if ((length != 25 && length != 32) || 1 == 0)
		{
			throw new InvalidDataException("Invalid Ruby compound extent");
		}
		int num = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1));
		if (num < 0 || num > 5)
		{
			throw new InvalidDataException("Invalid Ruby compound count");
		}
		int[] array = new int[num];
		for (int i = 0; i < num; i++)
		{
			int num2 = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(5 + i * 4));
			if (num2 < 0 || num2 >= 100)
			{
				throw new InvalidDataException("Invalid Ruby compound slot");
			}
			array[i] = num2;
		}
		if (array.Distinct().Count() != num)
		{
			throw new InvalidDataException("Repeated Ruby compound slot");
		}
		return array;
	}
}
