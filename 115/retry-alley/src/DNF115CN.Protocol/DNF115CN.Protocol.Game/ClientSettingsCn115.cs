using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class ClientSettingsCn115
{
	public sealed record Entry(ushort Key, ushort Value);

	public sealed record Request(byte Opaque0, byte Scope, ushort RawTag, Entry[] Entries);

	public sealed record WarpFavorite(byte Slot, byte[] Value);

	public const byte CharacterScope = 0;

	public const byte AccountScope = 1;

	public const byte WarpFavoritesGroup = 11;

	public const ushort AccountRestoreOpcode = 2820;

	public const int DisplayCapacity = 298;

	public const int EntrySize = 4;

	public const int ReplyEntrySize = 6;

	public const int ReplyHeaderSize = 17;

	public const int TrailerSize = 5;

	public const int WarpFavoriteSlots = 10;

	public const int WarpFavoriteSize = 12;

	private const byte ReplyEntryMark = 3;

	private const int DisplayGroupEnd = 901;

	private const int WarpFavoriteRowSize = 14;

	public static byte[] RestoreAccount(IReadOnlyList<Entry> entries, IReadOnlyList<WarpFavorite>? favorites = null)
	{
		if (entries.Count > 298 || entries.Any((Entry e) => e.Key >= 298) || entries.Select((Entry e) => e.Key).Distinct().Count() != entries.Count)
		{
			throw new ArgumentException("Invalid display settings keys", "entries");
		}
		if (favorites == null)
		{
			favorites = Array.Empty<WarpFavorite>();
		}
		if (favorites.Any((WarpFavorite f) => f.Slot >= 10 || f.Value.Length != 12) || favorites.Select((WarpFavorite f) => f.Slot).Distinct().Count() != favorites.Count)
		{
			throw new ArgumentException("Invalid dungeon favorites", "favorites");
		}
		byte[] array = new byte[8193];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), (ushort)((favorites.Count == 0) ? 1u : 2u));
		array[3] = 1;
		array[4] = 2;
		array[5] = ((entries.Count != 0) ? ((byte)1) : ((byte)0));
		Span<byte> span = array.AsSpan(7, 596);
		span.Fill(byte.MaxValue);
		foreach (Entry entry in entries)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(entry.Key * 2), entry.Value);
			array[603 + entry.Key] = 1;
		}
		if (favorites.Count == 0)
		{
			return array;
		}
		Span<byte> span2 = array.AsSpan(901, 134);
		span2[0] = 11;
		span2[1] = 2;
		span2[2] = 1;
		for (int num = 0; num < 10; num++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(span2.Slice(4 + num * 12 + 4), -1);
		}
		foreach (WarpFavorite favorite in favorites)
		{
			favorite.Value.CopyTo(span2.Slice(4 + favorite.Slot * 12));
			span2[124 + favorite.Slot] = 1;
		}
		return array;
	}

	public static WarpFavorite[] ParseWarpFavorites(ReadOnlySpan<byte> plain)
	{
		if (plain.Length < 8 || plain.Length % 8 != 0 || plain[1] != 1 || plain[2] != 11)
		{
			throw new InvalidDataException("Unsupported dungeon favorites body");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(plain.Slice(4));
		if ((num > 10 || num == 0) ? true : false)
		{
			throw new InvalidDataException("Invalid dungeon favorites count");
		}
		int num2 = (int)(8 + num * 14);
		if (((num2 + 7) & -8) != plain.Length || plain.Slice(num2).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Dungeon favorites body does not match its count");
		}
		WarpFavorite[] array = new WarpFavorite[num];
		for (int i = 0; i < array.Length; i++)
		{
			ReadOnlySpan<byte> source = plain.Slice(8 + i * 14, 14);
			ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(source);
			if (slot >= 10 || array.Take(i).Any((WarpFavorite r) => r.Slot == slot))
			{
				throw new InvalidDataException("Invalid or repeated dungeon favorite slot");
			}
			array[i] = new WarpFavorite((byte)slot, source.Slice(2).ToArray());
		}
		return array;
	}

	public static Request Parse(ReadOnlySpan<byte> plain)
	{
		if (plain.Length < 8 || plain.Length % 8 != 0)
		{
			throw new InvalidDataException("Unsupported client settings body size");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(plain.Slice(4));
		if (num == 0 || num > (plain.Length - 8) / 4)
		{
			throw new InvalidDataException("Client settings entry count exceeds the body");
		}
		Entry[] array = new Entry[num];
		for (int i = 0; i < array.Length; i++)
		{
			ReadOnlySpan<byte> source = plain.Slice(8 + i * 4, 4);
			array[i] = new Entry(BinaryPrimitives.ReadUInt16LittleEndian(source), BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(2)));
		}
		if (plain.Slice(8 + array.Length * 4).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Unexpected client settings padding");
		}
		return new Request(plain[0], plain[1], BinaryPrimitives.ReadUInt16LittleEndian(plain.Slice(2)), array);
	}

	public static byte[] Saved(Request request, ReadOnlySpan<byte> trailer)
	{
		if (request.Scope != 1)
		{
			throw new ArgumentException("Only account-scope display replies use this writer");
		}
		if (trailer.Length != 5)
		{
			throw new ArgumentException("Expected five trailer bytes");
		}
		byte[] array = new byte[(17 + request.Entries.Length * 6 + 5 + 7) & -8];
		array[0] = 1;
		array[1] = request.Scope;
		array[2] = (byte)request.RawTag;
		array[9] = 1;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(13), (uint)request.Entries.Length);
		for (int i = 0; i < request.Entries.Length; i++)
		{
			Span<byte> destination = array.AsSpan(17 + i * 6);
			BinaryPrimitives.WriteUInt16LittleEndian(destination, request.Entries[i].Key);
			BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(2), request.Entries[i].Value);
			destination[5] = 3;
		}
		trailer.CopyTo(array.AsSpan(17 + request.Entries.Length * 6));
		return array;
	}
}
