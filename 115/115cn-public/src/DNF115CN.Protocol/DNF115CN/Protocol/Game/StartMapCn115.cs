using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class StartMapCn115
{
	public sealed record SpecialPassiveObjectItem(byte ScriptLineNum, uint ItemUniqueId, uint ItemIndex, uint Data, ushort Durability = 0, byte AmplifyType = 0, ushort AmplifyValue = 0, ushort OwnerKey = 0, byte Flag = 0);

	public sealed record Body(byte[] Prefix, uint MapId, byte[][] Records, byte PartySlot, byte[] Trailer)
	{
		public bool HellFog { get; set; }

		public SpecialPassiveObjectItem[] SpecialPassiveObjectItems { get; set; } = Array.Empty<SpecialPassiveObjectItem>();
	}

	public const int PrefixSize = 32;

	public const int RecordSize = 22;

	public const int SpecialPassiveObjectItemSize = 21;

	public static byte[] BuildRevisit(byte[] prefix, byte partySlot)
	{
		if (prefix.Length != 32 || prefix[2] > 2)
		{
			throw new ArgumentException("Invalid revisit prefix");
		}
		byte[] array = new byte[34];
		prefix.CopyTo(array, 0);
		array[31] = 0;
		array[33] = partySlot;
		return array;
	}

	public static Body Parse(byte[] plain, bool compressed)
	{
		if (plain.Length < 46 || plain[31] != 1)
		{
			throw new InvalidDataException("Expected observed initial-room notification29");
		}
		byte b = plain[36];
		int num = 37 + b * 22;
		if (num >= plain.Length)
		{
			throw new InvalidDataException("Unrecognized notification29 record count/length");
		}
		byte specialCount = plain[num];
		int afterSpecial = num + 1 + specialCount * SpecialPassiveObjectItemSize;
		int num2 = afterSpecial + 8;
		int num3 = (compressed ? num2 : ((num2 + 7) & -8));
		if (plain.Length != num3)
		{
			throw new InvalidDataException("Unrecognized notification29 record count/length");
		}
		if (plain[afterSpecial] > 1 || plain[afterSpecial + 1] != 0)
		{
			throw new InvalidDataException("Unsupported notification29 auxiliary collections");
		}
		if (((ReadOnlySpan<byte>)plain.AsSpan(num2)).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Nonzero notification29 block padding");
		}
		byte[][] array = new byte[b][];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = plain.AsSpan(37 + i * 22, 22).ToArray();
		}
		SpecialPassiveObjectItem[] specialItems = new SpecialPassiveObjectItem[specialCount];
		for (int i = 0; i < specialItems.Length; i++)
		{
			ReadOnlySpan<byte> entry = plain.AsSpan(num + 1 + i * SpecialPassiveObjectItemSize, SpecialPassiveObjectItemSize);
			specialItems[i] = new SpecialPassiveObjectItem(
				entry[0],
				BinaryPrimitives.ReadUInt32LittleEndian(entry.Slice(1)),
				BinaryPrimitives.ReadUInt32LittleEndian(entry.Slice(5)),
				BinaryPrimitives.ReadUInt32LittleEndian(entry.Slice(9)),
				BinaryPrimitives.ReadUInt16LittleEndian(entry.Slice(13)),
				entry[15],
				BinaryPrimitives.ReadUInt16LittleEndian(entry.Slice(16)),
				BinaryPrimitives.ReadUInt16LittleEndian(entry.Slice(18)),
				entry[20]);
		}
		return new Body(plain[..32], BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(32)), array, plain[afterSpecial + 2], plain.AsSpan(afterSpecial + 3, 5).ToArray())
		{
			HellFog = (plain[afterSpecial] != 0),
			SpecialPassiveObjectItems = specialItems
		};
	}

	public static byte[] Build(Body body, bool compressed)
	{
		SpecialPassiveObjectItem[] specialItems = body.SpecialPassiveObjectItems ?? Array.Empty<SpecialPassiveObjectItem>();
		if (body.Prefix.Length != 32 || body.Prefix[31] != 1 || body.Records.Length > 255 || specialItems.Length > 255 || body.Trailer.Length != 5)
		{
			throw new ArgumentException("Invalid initial-room fields");
		}
		int num = 37 + body.Records.Length * 22;
		int afterSpecial = num + 1 + specialItems.Length * SpecialPassiveObjectItemSize;
		int num2 = afterSpecial + 8;
		byte[] array = new byte[compressed ? num2 : ((num2 + 7) & -8)];
		body.Prefix.CopyTo(array, 0);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(32), body.MapId);
		array[36] = (byte)body.Records.Length;
		for (int i = 0; i < body.Records.Length; i++)
		{
			if (body.Records[i].Length != 22)
			{
				throw new ArgumentException("Invalid notification29 record width");
			}
			body.Records[i].CopyTo(array, 37 + i * 22);
		}
		array[num] = (byte)specialItems.Length;
		for (int i = 0; i < specialItems.Length; i++)
		{
			SpecialPassiveObjectItem item = specialItems[i];
			Span<byte> entry = array.AsSpan(num + 1 + i * SpecialPassiveObjectItemSize, SpecialPassiveObjectItemSize);
			entry[0] = item.ScriptLineNum;
			BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(1), item.ItemUniqueId);
			BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(5), item.ItemIndex);
			BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(9), item.Data);
			BinaryPrimitives.WriteUInt16LittleEndian(entry.Slice(13), item.Durability);
			entry[15] = item.AmplifyType;
			BinaryPrimitives.WriteUInt16LittleEndian(entry.Slice(16), item.AmplifyValue);
			BinaryPrimitives.WriteUInt16LittleEndian(entry.Slice(18), item.OwnerKey);
			entry[20] = item.Flag;
		}
		array[afterSpecial] = (body.HellFog ? ((byte)1) : ((byte)0));
		array[afterSpecial + 2] = body.PartySlot;
		body.Trailer.CopyTo(array, afterSpecial + 3);
		return array;
	}
}
