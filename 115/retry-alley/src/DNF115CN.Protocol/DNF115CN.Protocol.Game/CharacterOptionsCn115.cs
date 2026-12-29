using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class CharacterOptionsCn115
{
	public sealed record Group(byte Id, ClientSettingsCn115.Entry[] Entries);

	public static bool Supports(byte group)
	{
		if ((uint)(group - 18) <= 2u)
		{
			return true;
		}
		return false;
	}

	public static int Capacity(byte group)
	{
		switch (group)
		{
		case 18:
			return 6;
		case 19:
		case 20:
			return 128;
		default:
			throw new ArgumentOutOfRangeException("group");
		}
	}

	public static ClientSettingsCn115.Request Parse(ReadOnlySpan<byte> plain)
	{
		ClientSettingsCn115.Request request = ClientSettingsCn115.Parse(plain);
		byte b = (byte)request.RawTag;
		if (request.Scope != 0 || !Supports(b) || plain.Length != ((8 + 4 * request.Entries.Length + 7) & -8))
		{
			throw new InvalidDataException("Invalid character options request");
		}
		Validate(b, request.Entries);
		return request;
	}

	private static void Validate(byte group, IReadOnlyList<ClientSettingsCn115.Entry> entries)
	{
		int capacity = Capacity(group);
		if (entries.Count > capacity || entries.Any((ClientSettingsCn115.Entry e) => e.Key >= capacity) || entries.Select((ClientSettingsCn115.Entry e) => e.Key).Distinct().Count() != entries.Count)
		{
			throw new InvalidDataException("Invalid character options entries");
		}
	}

	public static byte[] AppendToDungeonSettings(byte[] body, IReadOnlyList<Group> groups)
	{
		if (body.Length != 5121 || BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1)) != 1 || body[3] != 5 || groups.Count != 3 || !groups.Select((Group g) => g.Id).Order().SequenceEqual(new byte[3] { 18, 19, 20 }))
		{
			throw new ArgumentException("Expected the current complete character settings groups");
		}
		byte[] array = body.ToArray();
		int num = 532;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), 4);
		foreach (Group item in groups.OrderBy((Group g) => g.Id))
		{
			Validate(item.Id, item.Entries);
			int num2 = Capacity(item.Id);
			array[num] = item.Id;
			array[num + 1] = (byte)((item.Id != 18) ? 1 : 3);
			array[num + 2] = ((item.Entries.Length != 0) ? ((byte)1) : ((byte)0));
			array.AsSpan(num + 4, num2 * 2).Fill(byte.MaxValue);
			ClientSettingsCn115.Entry[] entries = item.Entries;
			foreach (ClientSettingsCn115.Entry entry in entries)
			{
				BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num + 4 + entry.Key * 2), entry.Value);
				array[num + 4 + num2 * 2 + entry.Key] = 1;
			}
			num += 4 + num2 * 3;
		}
		return array;
	}
}
