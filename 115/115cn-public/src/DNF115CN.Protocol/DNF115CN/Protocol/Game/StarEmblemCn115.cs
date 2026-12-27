using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class StarEmblemCn115
{
	public sealed record Request(int Group, int BagSlot, uint Item, int Slot, uint Previous);

	public sealed record Entry(int Group, int Slot, uint Item);

	public const int StateSize = 124;

	public static int Slots(int group)
	{
		switch (group)
		{
		case 0:
		case 1:
		case 2:
		case 3:
			return 4;
		case 4:
			return 6;
		case 5:
		case 6:
			return 2;
		default:
			return 0;
		}
	}

	public static int Offset(int group, int slot)
	{
		if (slot < 0 || slot >= Slots(group))
		{
			throw new InvalidDataException("Invalid star emblem position");
		}
		if (group > 4)
		{
			return 108 + (group - 5) * 8 + slot * 4;
		}
		return group * 20 + 4 + slot * 4;
	}

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 32 || body[0] != 0 || body.Slice(21).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Unsupported star emblem request extension");
		}
		Request request = new Request(BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(5)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(9)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(13)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(17)));
		Offset(request.Group, request.Slot);
		if (request.BagSlot < -1 || request.BagSlot > 32767 || request.Item == 0 || request.Previous == 0 || request.BagSlot == -1 != (request.Item == uint.MaxValue) || (request.Item == uint.MaxValue && request.Previous == uint.MaxValue))
		{
			throw new InvalidDataException("Invalid star emblem item identity");
		}
		return request;
	}

	public static byte[] Failure(ushort error, ReadOnlySpan<byte> trailer)
	{
		if (trailer.Length != 5)
		{
			throw new ArgumentException("Expected five-byte packet trailer");
		}
		byte[] array = new byte[24];
		array[0] = 0;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		trailer.CopyTo(array.AsSpan(17));
		return array;
	}

	public static byte[] Success(Request request, ReadOnlySpan<byte> trailer)
	{
		if (trailer.Length != 5)
		{
			throw new ArgumentException("Expected five-byte packet trailer");
		}
		Offset(request.Group, request.Slot);
		byte[] array = new byte[24];
		array[0] = 1;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(5), (request.BagSlot < 0) ? 1u : 2u);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(9), request.Slot);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(13), request.Item);
		trailer.CopyTo(array.AsSpan(17));
		return array;
	}

	public static byte[] Apply(ReadOnlySpan<byte> entityTail, IReadOnlyList<Entry> entries)
	{
		if (entityTail.Length < 124)
		{
			throw new ArgumentException("Missing entity star state");
		}
		byte[] array = entityTail.ToArray();
		Span<byte> span = array.AsSpan(array.Length - 124);
		for (int i = 0; i < 5; i++)
		{
			if (span[i * 20] != i)
			{
				throw new InvalidDataException("Unrecognized entity star group header");
			}
		}
		for (int j = 0; j < 7; j++)
		{
			for (int k = 0; k < Slots(j); k++)
			{
				BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(Offset(j, k)), uint.MaxValue);
			}
		}
		HashSet<(int, int)> hashSet = new HashSet<(int, int)>();
		foreach (Entry entry in entries)
		{
			uint item = entry.Item;
			bool flag = ((item == 0 || item == uint.MaxValue) ? true : false);
			if (flag || !hashSet.Add((entry.Group, entry.Slot)))
			{
				throw new InvalidDataException("Invalid or repeated star emblem");
			}
			BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(Offset(entry.Group, entry.Slot)), entry.Item);
		}
		return array;
	}

	public static byte[] ApplyEntityTail(ReadOnlySpan<byte> entityTail, ReadOnlySpan<byte> symbols)
	{
		if (entityTail.Length < StateSize)
		{
			throw new ArgumentException("Missing entity star state", nameof(entityTail));
		}
		if (symbols.Length != SymbolEmblemResonanceCn115.SymbolsSize)
		{
			throw new ArgumentException("Expected 15-byte symbol resonance state", nameof(symbols));
		}
		byte[] array = entityTail.ToArray();
		Span<byte> span = array.AsSpan(array.Length - StateSize);
		for (int i = 0; i < SymbolEmblemResonanceCn115.SymbolCount; i++)
		{
			if (span[i * 20] != i)
			{
				throw new InvalidDataException("Unrecognized entity star group header");
			}
			int src = i * 3;
			if (symbols[src] != i)
			{
				throw new InvalidDataException("Unrecognized symbol resonance header");
			}
			span[i * 20] = symbols[src];
			span[i * 20 + 1] = symbols[src + 1];
			span[i * 20 + 2] = symbols[src + 2];
		}
		return array;
	}

	public static byte[] ReadSymbols(ReadOnlySpan<byte> entityTail)
	{
		if (entityTail.Length < StateSize)
		{
			throw new ArgumentException("Missing entity star state", nameof(entityTail));
		}
		ReadOnlySpan<byte> span = entityTail.Slice(entityTail.Length - StateSize);
		byte[] symbols = new byte[SymbolEmblemResonanceCn115.SymbolsSize];
		for (int i = 0; i < SymbolEmblemResonanceCn115.SymbolCount; i++)
		{
			symbols[i * 3] = span[i * 20];
			symbols[i * 3 + 1] = span[i * 20 + 1];
			symbols[i * 3 + 2] = span[i * 20 + 2];
		}
		return symbols;
	}

	public static byte[] BagDelta(IReadOnlyList<byte[]> cores, ReadOnlySpan<byte> trailer)
	{
		int count = cores.Count;
		bool flag = ((count > 255 || count == 0) ? true : false);
		if (flag || cores.Any((byte[] c) => c.Length != 212) || trailer.Length != 5)
		{
			throw new ArgumentException("Invalid N1669 inventory delta");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)0);
		binaryWriter.Write((ushort)cores.Count);
		foreach (byte[] core in cores)
		{
			binaryWriter.Write(core);
		}
		binaryWriter.Write(trailer);
		return memoryStream.ToArray();
	}
}
