using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class HotkeysCn115
{
	public sealed record Entry(ushort Action, ushort Key);

	public sealed record Request(byte Scope, byte Group, Entry[] Entries);

	public const ushort SaveOpcode = 2377;

	public const ushort RestoreOpcode = 2822;

	public const byte CharacterScope = 0;

	public const byte AccountScope = 1;

	public const byte NormalGroup = 3;

	public const byte CreatorGroup = 4;

	public static int Capacity(byte group)
	{
		if ((uint)(group - 3) <= 1u)
		{
			return 158;
		}
		throw new ArgumentOutOfRangeException("group");
	}

	public static Request Parse(ReadOnlySpan<byte> plain)
	{
		bool flag = plain.Length < 8 || plain.Length % 8 != 0 || plain[1] > 1;
		if (!flag)
		{
			byte b = plain[2];
			bool flag2 = (uint)(b - 3) <= 1u;
			flag = !flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid keyboard header or scope");
		}
		int num = Capacity(plain[2]);
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(plain.Slice(4));
		if (num2 > num || plain.Length != (uint)((int)(8 + num2 * 4 + 7) & -8))
		{
			throw new InvalidDataException("Invalid keyboard entry count or body size");
		}
		HashSet<ushort> hashSet = new HashSet<ushort>();
		Entry[] array = new Entry[num2];
		for (int i = 0; i < array.Length; i++)
		{
			ReadOnlySpan<byte> source = plain.Slice(8 + i * 4);
			ushort num3 = BinaryPrimitives.ReadUInt16LittleEndian(source);
			if (num3 >= num || !hashSet.Add(num3))
			{
				throw new InvalidDataException("Duplicate or out-of-range keyboard action");
			}
			array[i] = new Entry(num3, BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(2)));
		}
		int entriesEnd = checked(8 + array.Length * 4);
		if (plain.Slice(entriesEnd).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Unexpected keyboard settings padding");
		}
		return new Request(plain[1], plain[2], array);
	}

	public static byte[] Saved(Request request, bool accountPresent, bool characterPresent, ReadOnlySpan<byte> trailer)
	{
		Validate(request.Scope, request.Group, request.Entries);
		byte[] array = ClientSettingsCn115.Saved(new ClientSettingsCn115.Request(0, 1, request.Group, request.Entries.Select((Entry e) => new ClientSettingsCn115.Entry(e.Action, e.Key)).ToArray()), trailer);
		array[1] = request.Scope;
		array[9] = (accountPresent ? ((byte)1) : ((byte)0));
		array[10] = (characterPresent ? ((byte)1) : ((byte)0));
		return array;
	}

	public static byte[] Restore(byte scope, byte group, IReadOnlyList<Entry>? entries)
	{
		Validate(scope, group, entries ?? Array.Empty<Entry>());
		int num = Capacity(group);
		byte[] array = new byte[5122];
		array[1] = scope;
		array[2] = group;
		array[3] = 3;
		array[4] = ((entries != null) ? ((byte)1) : ((byte)0));
		array.AsSpan(6, num * 2).Fill(byte.MaxValue);
		foreach (Entry item in entries ?? Array.Empty<Entry>())
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(6 + item.Action * 2), item.Key);
			array[6 + num * 2 + item.Action] = 1;
		}
		return array;
	}

	private static void Validate(byte scope, byte group, IReadOnlyList<Entry> entries)
	{
		int capacity = Capacity(group);
		if (scope > 1 || entries.Count > capacity || entries.Any((Entry e) => e.Action >= capacity) || entries.Select((Entry e) => e.Action).Distinct().Count() != entries.Count)
		{
			throw new ArgumentException("Invalid keyboard scope or actions");
		}
	}
}
