using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class RosterBackgroundCn115
{
	public sealed record Background(byte Category, ushort Id);

	public sealed record Selection(Background Background, ushort Page);

	public sealed record Owned(Background Background, uint ExpiresAt);

	public const ushort SelectCommand = 1725;

	public const ushort Notification = 1759;

	public const uint TicketAction = 237u;

	public const int Pages = 5;

	public static Selection Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16 || body.Slice(5).IndexOfAnyExcept((byte)0) >= 0 || body[0] > 1)
		{
			throw new InvalidDataException("Invalid roster background request");
		}
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(1));
		ushort num2 = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(3));
		if (num2 >= 5 || num > 32767)
		{
			throw new InvalidDataException("Invalid background page or identity");
		}
		return new Selection(new Background(body[0], num), num2);
	}

	public static byte[] Restore(IReadOnlyList<Background> selected, IReadOnlyList<Owned> owned, byte opaque = 0)
	{
		if (selected.Count != 5 || owned.Count > 255 || selected.Any((Background b) => b.Category > 1 || b.Id > 32767) || owned.Any((Owned b) => b.Background.Category != 1 || b.Background.Id > 32767 || b.ExpiresAt > int.MaxValue) || owned.Select((Owned b) => b.Background).Distinct().Count() != owned.Count)
		{
			throw new InvalidDataException("Invalid roster background snapshot");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		foreach (Background item in selected)
		{
			binaryWriter.Write(item.Category);
			binaryWriter.Write(item.Id);
			binaryWriter.Write(0u);
		}
		binaryWriter.Write(opaque);
		binaryWriter.Write((byte)owned.Count);
		foreach (Owned item2 in owned)
		{
			binaryWriter.Write(item2.Background.Category);
			binaryWriter.Write(item2.Background.Id);
			binaryWriter.Write(item2.ExpiresAt);
		}
		return memoryStream.ToArray();
	}
}
