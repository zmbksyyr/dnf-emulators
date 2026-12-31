using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class ExplorerCollectionCn115
{
	public const ushort Candidates = 1468;

	public const ushort RegisterCharacter = 1469;

	public const ushort RemoveCharacter = 1470;

	public const ushort RegisterBook = 2139;

	public const ushort BookState = 2425;

	public static ExplorerClassCn115? ReadClass(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		bool flag = ((length == 2 || length == 8 || length == 16) ? true : false);
		if (!flag || body.Slice(2).ContainsAnyExcept((byte)0) || (body[1] & 0x80) != 0)
		{
			return null;
		}
		return new ExplorerClassCn115(body[0], (byte)(body[1] & 0xF), (byte)((body[1] >> 4) & 7));
	}

	public static ExplorerCharacterRegistrationCn115? ReadCharacterRegistration(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		bool flag = (uint)(length - 7) <= 1u;
		if (!flag || body.Slice(7).ContainsAnyExcept((byte)0) || (body[6] & 0x80) != 0)
		{
			return null;
		}
		return new ExplorerCharacterRegistrationCn115(body[0], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1)), new ExplorerClassCn115(body[5], (byte)(body[6] & 0xF), (byte)((body[6] >> 4) & 7)));
	}

	public static ExplorerBookRegistrationCn115? ReadBookRegistration(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		bool flag = ((length == 14 || length == 16) ? true : false);
		if (!flag || body.Slice(14).ContainsAnyExcept((byte)0))
		{
			return null;
		}
		ExplorerBookRegistrationCn115 value = new ExplorerBookRegistrationCn115(BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5)), body[9], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(10)));
		if (value.Book > 1 || value.Operation != 0 || value.Space != 0)
		{
			return null;
		}
		return value;
	}

	public static byte[] Character(ExplorerCharacterCn115 item) => CharacterRow(item, candidate: false);

	private static byte[] CharacterRow(ExplorerCharacterCn115 item, bool candidate)
	{
		if (item.Name.Length > 29 || ((ReadOnlySpan<byte>)item.Name).Contains((byte)0))
		{
			throw new ArgumentException("Invalid explorer character name");
		}
		byte[] array = new byte[52];
		array[0] = item.Job;
		array[1] = item.Growth;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), item.Key);
		// Candidates display the level at +8 and reserve eight extra bytes before the name.
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8), candidate ? item.Level : item.Id);
		int offset = candidate ? 20 : 12;
		item.Name.AsSpan(0, Math.Min(item.Name.Length, 42 - offset)).CopyTo(array.AsSpan(offset));
		array[42] = item.Server;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(44), item.Awakening);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(48), item.Level);
		return array;
	}

	public static byte[] CandidatesReply(byte server, IReadOnlyList<ExplorerCharacterCn115> characters)
	{
		if (characters.Count > 255)
		{
			throw new ArgumentException("Too many explorer candidates");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)1);
		binaryWriter.Write((byte)1);
		binaryWriter.Write(server);
		binaryWriter.Write((byte)characters.Count);
		foreach (ExplorerCharacterCn115 character in characters)
		{
			binaryWriter.Write(CharacterRow(character, candidate: true));
		}
		return memoryStream.ToArray();
	}

	public static byte[] CharacterReply(ExplorerCharacterCn115 character)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)1);
		binaryWriter.Write(52u);
		binaryWriter.Write(Character(character));
		return memoryStream.ToArray();
	}

	public static byte[] Roster(IReadOnlyList<ExplorerCharacterCn115> registered, IReadOnlyList<ExplorerClassCn115> attained)
	{
		if (registered.Count > 100 || attained.Count > 100)
		{
			throw new ArgumentException("Explorer roster exceeds native bounds");
		}
		byte[] array = new byte[5500];
		for (int i = 0; i < registered.Count; i++)
		{
			Character(registered[i]).CopyTo(array, i * 52);
		}
		for (int j = 0; j < attained.Count; j++)
		{
			array[5200 + j * 3] = attained[j].Job;
			array[5201 + j * 3] = attained[j].Growth;
			array[5202 + j * 3] = attained[j].Awakening;
		}
		return array;
	}

	public static byte[] BookReply(bool success, ExplorerBookRegistrationCn115 request, uint item, ushort error = 3)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(success ? ((byte)1) : ((byte)0));
		if (!success)
		{
			binaryWriter.Write(error);
		}
		binaryWriter.Write(request.Operation);
		binaryWriter.Write(request.Book);
		binaryWriter.Write(item);
		return memoryStream.ToArray();
	}

	public static byte[] Book(uint book, IReadOnlyList<uint> items, IReadOnlyList<uint> groups)
	{
		if (book > 1)
		{
			throw new ArgumentOutOfRangeException("book");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(book);
		binaryWriter.Write((uint)items.Count);
		foreach (uint item in items)
		{
			binaryWriter.Write(item);
		}
		binaryWriter.Write((uint)groups.Count);
		foreach (uint group in groups)
		{
			binaryWriter.Write(group);
		}
		return memoryStream.ToArray();
	}
}
