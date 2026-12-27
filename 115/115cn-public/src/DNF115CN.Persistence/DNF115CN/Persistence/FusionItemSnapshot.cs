using System;
using System.Buffers.Binary;
using System.IO;
using System.Text.Json;

namespace DNF115CN.Persistence;

public static class FusionItemSnapshot
{
	public static byte[]? Optional(byte[] bytes)
	{
		if (bytes.Length != 0)
		{
			return bytes;
		}
		return null;
	}

	public static byte[] Capture(InventoryItemRecord stone)
	{
		Validate(stone);
		return JsonSerializer.SerializeToUtf8Bytes(stone);
	}

	public static InventoryItemRecord Restore(byte[] bytes)
	{
		int num = bytes.Length;
		if ((num > 262144 || num == 0) ? true : false)
		{
			throw new InvalidDataException("Invalid fusion snapshot extent");
		}
		try
		{
			InventoryItemRecord? inventoryItemRecord = JsonSerializer.Deserialize<InventoryItemRecord>(bytes) ?? throw new InvalidDataException("Missing fusion snapshot");
			Validate(inventoryItemRecord);
			return inventoryItemRecord;
		}
		catch (JsonException innerException)
		{
			throw new InvalidDataException("Invalid saved fusion snapshot", innerException);
		}
	}

	private static void Validate(InventoryItemRecord stone)
	{
		bool flag = stone.Instance <= 0;
		if (!flag)
		{
			uint item = stone.Item;
			bool flag2 = ((item > int.MaxValue || item == 0) ? true : false);
			flag = flag2;
		}
		if (!flag)
		{
			byte[] state = stone.State;
			if (state != null && state.Length == 212 && BinaryPrimitives.ReadUInt32LittleEndian(stone.State.AsSpan(2)) == stone.Item && stone.Sockets != null && stone.Auxiliary != null && stone.Sockets.Length <= 65536 && stone.Auxiliary.Length <= 65536)
			{
				state = stone.Fusion;
				if (state == null || state.Length <= 0)
				{
					return;
				}
			}
		}
		throw new InvalidDataException("Invalid or nested fusion stone instance");
	}
}
