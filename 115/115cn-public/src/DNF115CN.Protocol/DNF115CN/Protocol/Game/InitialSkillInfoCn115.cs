using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class InitialSkillInfoCn115
{
	public sealed record Skill(byte Slot, ushort Id, byte Level, byte[] Command);

	public sealed record Page(uint Sp, uint Tp, IReadOnlyList<Skill> Skills, uint Points, byte[] Enhancement, byte[] Evolution);

	public static byte[] BuildState(uint level, IReadOnlyList<Page> pages)
	{
		if (pages.Count != 2)
		{
			throw new ArgumentException("Expected two skill pages");
		}
		ProtobufWriter protobufWriter = new ProtobufWriter().WriteVarint(1, level);
		foreach (Page page in pages)
		{
			if (page.Enhancement.Length != 21 || page.Evolution.Length < 40 || page.Evolution.Length > 1632 || page.Evolution.Length % 8 != 0)
			{
				throw new ArgumentException("Invalid skill customization collections");
			}
			ProtobufWriter protobufWriter2 = new ProtobufWriter().WriteVarint(1, page.Sp).WriteVarint(2, page.Tp);
			foreach (Skill skill in page.Skills)
			{
				ProtobufWriter protobufWriter3 = new ProtobufWriter().WriteVarint(1, skill.Slot).WriteVarint(2, skill.Id).WriteVarint(3, skill.Level);
				byte[] command = skill.Command;
				foreach (byte b in command)
				{
					protobufWriter3.WriteVarint(4, b);
				}
				protobufWriter2.WriteBytes(3, protobufWriter3.ToArray());
			}
			protobufWriter2.WriteVarint(4, page.Points);
			for (int j = 0; j < 3; j++)
			{
				Span<byte> span = page.Enhancement.AsSpan(j * 7, 7);
				protobufWriter2.WriteBytes(5, new ProtobufWriter().WriteVarint(1, (uint)j).WriteVarint(2, BinaryPrimitives.ReadUInt16LittleEndian(span)).WriteVarint(3, BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(2)))
					.ToArray());
			}
			for (int k = 0; k < page.Evolution.Length / 8; k++)
			{
				Span<byte> span2 = page.Evolution.AsSpan(k * 8, 8);
				protobufWriter2.WriteBytes(6, new ProtobufWriter().WriteVarint(1, BinaryPrimitives.ReadUInt16LittleEndian(span2)).WriteVarint(2, BinaryPrimitives.ReadUInt32LittleEndian(span2.Slice(2))).WriteVarint(3, span2[6])
					.ToArray());
			}
			protobufWriter.WriteBytes(2, protobufWriter2.ToArray());
		}
		return protobufWriter.ToLengthPrefixedArray();
	}

	public static byte[] Build(uint header, IReadOnlyList<Skill> skills)
	{
		return BuildPages(header, new _003C_003Ez__ReadOnlyArray<IReadOnlyList<Skill>>(new IReadOnlyList<Skill>[2] { skills, skills }));
	}

	public static byte[] BuildPages(uint header, IReadOnlyList<IReadOnlyList<Skill>> pages)
	{
		if (pages.Count != 2)
		{
			throw new ArgumentException("Expected two CN115 skill pages");
		}
		ProtobufWriter protobufWriter = new ProtobufWriter().WriteVarint(1, header);
		foreach (IReadOnlyList<Skill> page in pages)
		{
			protobufWriter.WriteBytes(2, BuildPage(page));
		}
		return protobufWriter.ToLengthPrefixedArray();
	}

	private static byte[] BuildPage(IReadOnlyList<Skill> skills)
	{
		if (skills.Count == 0 || skills.Count > 255 || skills.Any((Skill s) => s.Level == 0) || skills.Select((Skill s) => s.Slot).Distinct().Count() != skills.Count || skills.Select((Skill s) => s.Id).Distinct().Count() != skills.Count)
		{
			throw new ArgumentException("Invalid initial skill list");
		}
		ProtobufWriter protobufWriter = new ProtobufWriter().WriteVarint(1, 0uL).WriteVarint(2, 0uL);
		foreach (Skill skill in skills)
		{
			ProtobufWriter protobufWriter2 = new ProtobufWriter().WriteVarint(1, skill.Slot).WriteVarint(2, skill.Id).WriteVarint(3, skill.Level);
			byte[] command = skill.Command;
			foreach (byte b in command)
			{
				protobufWriter2.WriteVarint(4, b);
			}
			protobufWriter.WriteBytes(3, protobufWriter2.ToArray());
		}
		protobufWriter.WriteVarint(4, 0uL);
		for (uint num2 = 0u; num2 < 3; num2++)
		{
			protobufWriter.WriteBytes(5, new ProtobufWriter().WriteVarint(1, num2).WriteVarint(2, 0uL).WriteVarint(3, 0uL)
				.ToArray());
		}
		for (int num3 = 0; num3 < 5; num3++)
		{
			protobufWriter.WriteBytes(6, new ProtobufWriter().WriteVarint(1, 0uL).WriteVarint(2, 0uL).WriteVarint(3, 0uL)
				.ToArray());
		}
		return protobufWriter.ToArray();
	}
}
