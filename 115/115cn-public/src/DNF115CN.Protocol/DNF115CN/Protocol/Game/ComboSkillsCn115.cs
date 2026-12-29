using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class ComboSkillsCn115
{
	public sealed record Cell(ushort Skill, ushort[] Chain);

	public sealed record Page(byte Index, Cell[] Cells);

	public static Page Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length < 2 || body[0] > 1)
		{
			throw new InvalidDataException("Invalid combo page");
		}
		Cell[] array = new Cell[body[1]];
		HashSet<ushort> hashSet = new HashSet<ushort>();
		int num = 2;
		for (int i = 0; i < array.Length; i++)
		{
			if (num + 3 > body.Length)
			{
				throw new InvalidDataException("Truncated combo cell");
			}
			ushort num2 = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(num));
			int num3 = body[num + 2];
			num += 3;
			bool flag = ((num2 > 32767 || num2 == 0) ? true : false);
			if (flag || !hashSet.Add(num2) || num + num3 * 2 > body.Length)
			{
				throw new InvalidDataException("Invalid combo cell");
			}
			ushort[] array2 = new ushort[num3];
			int num4 = 0;
			while (num4 < num3)
			{
				array2[num4] = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(num));
				ushort num5 = array2[num4];
				if ((num5 > 32767 || num5 == 0) ? true : false)
				{
					throw new InvalidDataException("Invalid combo skill");
				}
				num4++;
				num += 2;
			}
			array[i] = new Cell(num2, array2);
		}
		if (body.Length != (num + 3) / 4 * 4 || body.Slice(num).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid combo padding");
		}
		return new Page(body[0], array);
	}

	public static byte ClearPage(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16 || body[0] > 1 || body.Slice(1).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid combo reset page");
		}
		return body[0];
	}

	public static byte[] Encode(Page page)
	{
		if (page.Index > 1 || page.Cells.Length > 255)
		{
			throw new InvalidDataException("Invalid combo page");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(page.Index);
		binaryWriter.Write((byte)page.Cells.Length);
		Cell[] cells = page.Cells;
		foreach (Cell cell in cells)
		{
			if (cell.Chain.Length > 255)
			{
				throw new InvalidDataException("Combo chain is too long");
			}
			binaryWriter.Write(cell.Skill);
			binaryWriter.Write((byte)cell.Chain.Length);
			ushort[] chain = cell.Chain;
			foreach (ushort value in chain)
			{
				binaryWriter.Write(value);
			}
		}
		byte[] array = memoryStream.ToArray();
		Parse(SkillLearningCn115.Pad(array, 4));
		return array;
	}

	public static byte[] Restore(IReadOnlyList<Page> pages)
	{
		int count = pages.Count;
		bool flag = ((count < 1 || count > 2) ? true : false);
		if (flag || pages.Select((Page p) => p.Index).Distinct().Count() != pages.Count)
		{
			throw new InvalidDataException("Invalid combo restore pages");
		}
		return new byte[2]
		{
			0,
			(byte)pages.Count
		}.Concat(pages.SelectMany(Encode)).ToArray();
	}
}
