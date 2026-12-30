using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace DNF115CN.Protocol.Game;

public static class SkillMaterialCn115
{
	public static SkillMaterialRequestCn115? Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length < 16 || body.Length % 16 != 0)
		{
			return null;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body);
		if (num > 4096 || num > body.Length - 4 || body.Length - 4 - num > 15)
		{
			return null;
		}
		ReadOnlySpan<byte> bytes = body.Slice(4, (int)num);
		byte? b = null;
		List<SkillMaterialEntryCn115> list = new List<SkillMaterialEntryCn115>();
		HashSet<ushort> hashSet = new HashSet<ushort>();
		bool flag = false;
		while (!bytes.IsEmpty)
		{
			if (!Read(ref bytes, out var value) || !Read(ref bytes, out var value2))
			{
				return null;
			}
			switch (value)
			{
			case 16u:
				if (b.HasValue || value2 > 255)
				{
					return null;
				}
				b = (byte)value2;
				break;
			case 32u:
				if (flag || value2 != 0)
				{
					return null;
				}
				flag = true;
				break;
			case 26u:
			{
				if (list.Count >= 32 || value2 > bytes.Length)
				{
					return null;
				}
				SkillMaterialEntryCn115 skillMaterialEntryCn = ParseEntry(bytes.Slice(0, (int)value2));
				if ((object)skillMaterialEntryCn == null || !hashSet.Add(skillMaterialEntryCn.Slot))
				{
					return null;
				}
				list.Add(skillMaterialEntryCn);
				bytes = bytes.Slice((int)value2);
				break;
			}
			default:
				return null;
			}
		}
		if (!b.HasValue || list.Count <= 0)
		{
			return null;
		}
		return new SkillMaterialRequestCn115(b.Value, list);
	}

	private static SkillMaterialEntryCn115? ParseEntry(ReadOnlySpan<byte> message)
	{
		Span<uint> span = stackalloc uint[4];
		int num = 0;
		while (!message.IsEmpty)
		{
			bool flag = !Read(ref message, out var value);
			if (!flag)
			{
				bool flag2;
				switch (value)
				{
				case 8u:
				case 16u:
				case 24u:
				case 32u:
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				flag = !flag2;
			}
			if (flag || !Read(ref message, out var value2) || value2 > int.MaxValue)
			{
				return null;
			}
			int num2 = (int)(value / 8 - 1);
			if ((num & (1 << num2)) != 0)
			{
				return null;
			}
			num |= 1 << num2;
			span[num2] = value2;
		}
		if (num != 15 || (long)span[1] > 32767L || span[2] == 0 || span[3] == 0)
		{
			return null;
		}
		return new SkillMaterialEntryCn115(span[0], (ushort)span[1], span[2], span[3]);
	}

	private static bool Read(ref ReadOnlySpan<byte> bytes, out uint value)
	{
		value = 0u;
		for (int i = 0; i < 35; i += 7)
		{
			if (bytes.IsEmpty)
			{
				return false;
			}
			byte b = bytes[0];
			bytes = bytes.Slice(1);
			if (i == 28 && b > 15)
			{
				return false;
			}
			value |= (uint)((b & 0x7F) << i);
			if (b < 128)
			{
				return true;
			}
		}
		return false;
	}

	public static byte[] Reply(bool success, byte list, IReadOnlyList<SkillMaterialEntryCn115> entries)
	{
		ProtobufWriter protobufWriter = new ProtobufWriter().WriteVarint(1, list);
		if (success)
		{
			foreach (SkillMaterialEntryCn115 entry in entries)
			{
				protobufWriter.WriteBytes(2, new ProtobufWriter().WriteVarint(1, entry.Slot).WriteVarint(2, entry.Count).WriteVarint(3, entry.Reason)
					.ToArray());
			}
		}
		protobufWriter.WriteVarint(3, (ulong)(success ? (-1) : 19));
		byte[] array;
		if (!success)
		{
			List<byte> list2 = new List<byte>();
			list2.Add(0);
			list2.Add(19);
			list2.Add(0);
			list2.AddRange(protobufWriter.ToLengthPrefixedArray());
			array = list2.ToArray();
		}
		else
		{
			byte b = 1;
			byte[] array2 = protobufWriter.ToLengthPrefixedArray();
			int num = 0;
			byte[] array3 = new byte[1 + array2.Length];
			array3[num] = b;
			num++;
			ReadOnlySpan<byte> readOnlySpan = new ReadOnlySpan<byte>(array2);
			readOnlySpan.CopyTo(new Span<byte>(array3).Slice(num, readOnlySpan.Length));
			num += readOnlySpan.Length;
			array = array3;
		}
		byte[] array4 = new byte[(array.Length + 15) / 16 * 16];
		array.CopyTo(array4, 0);
		return array4;
	}
}
