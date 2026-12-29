using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class DungeonGuidesCn115
{
	public const ushort ImageOpcode = 1774;

	public const ushort RestoreOpcode = 2821;

	public const byte Group = 5;

	public const int Capacity = 175;

	public static bool ParseImage(ReadOnlySpan<byte> plain)
	{
		if (plain.Length != 8 || plain[1] > 1 || plain.Slice(2).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid Oculus guide-image request");
		}
		return plain[1] != 0;
	}

	public static ClientSettingsCn115.Request ParseSettings(ReadOnlySpan<byte> plain)
	{
		ClientSettingsCn115.Request request = ClientSettingsCn115.Parse(plain);
		if (request.Scope != 0 || (byte)request.RawTag != 5 || request.Entries.Length > 175 || plain.Length != ((8 + request.Entries.Length * 4 + 7) & -8) || request.Entries.Any((ClientSettingsCn115.Entry e) => e.Key >= 175) || request.Entries.Select((ClientSettingsCn115.Entry e) => e.Key).Distinct().Count() != request.Entries.Length)
		{
			throw new InvalidDataException("Invalid character dungeon settings");
		}
		return request;
	}

	public static byte[] Saved(ClientSettingsCn115.Request request, ReadOnlySpan<byte> trailer)
	{
		byte[] array = ClientSettingsCn115.Saved(request with
		{
			Scope = 1
		}, trailer);
		array[1] = 0;
		array[9] = 0;
		array[10] = 1;
		return array;
	}

	public static byte[] Restore(IReadOnlyList<ClientSettingsCn115.Entry> entries)
	{
		if (entries.Count > 175 || entries.Any((ClientSettingsCn115.Entry e) => e.Key >= 175) || entries.Select((ClientSettingsCn115.Entry e) => e.Key).Distinct().Count() != entries.Count)
		{
			throw new ArgumentException("Invalid character dungeon settings", "entries");
		}
		byte[] array = new byte[5121];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), 1);
		array[3] = 5;
		array[4] = 1;
		array[5] = ((entries.Count != 0) ? ((byte)1) : ((byte)0));
		array.AsSpan(7, 350).Fill(byte.MaxValue);
		foreach (ClientSettingsCn115.Entry entry in entries)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(7 + entry.Key * 2), entry.Value);
			array[357 + entry.Key] = 1;
		}
		return array;
	}
}
