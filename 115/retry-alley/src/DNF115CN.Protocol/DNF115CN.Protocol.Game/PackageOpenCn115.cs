using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class PackageOpenCn115
{
	public sealed record DirectRequest(ushort Slot, uint Count);

	public sealed record SelectionRequest(ushort Slot, uint Count, byte CategoryA, byte CategoryB, uint[] Items, IReadOnlyList<CeraPackageCn115.Choice> AvatarChoices);

	public sealed record Reward(uint Item, uint Quantity, byte Flag1 = 0, byte Flag2 = 0, uint Value = 0u, byte Flag3 = 0);

	public static SelectionRequest ParseSelection(ReadOnlySpan<byte> body, int selectedCount)
	{
		if ((selectedCount < 1 || selectedCount > 255) ? true : false)
		{
			throw new InvalidDataException("Invalid selection size");
		}
		int num = 8 + selectedCount * 4;
		if (body.Length < num + 2)
		{
			throw new InvalidDataException("Truncated selection choices");
		}
		byte b = body[num++];
		int num2 = num + b * 5 + 1;
		if (body.Length != (num2 + 7) / 8 * 8 || body.Slice(num2 - 1).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Unverified selection choices or padding");
		}
		ushort num3 = BinaryPrimitives.ReadUInt16LittleEndian(body);
		uint num4 = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(2));
		bool flag = num3 < 3 || num3 > 32767;
		if (!flag)
		{
			bool flag2 = ((num4 > 10000 || num4 == 0) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid selected package source");
		}
		uint[] array = new uint[selectedCount];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(8 + i * 4));
			uint num5 = array[i];
			if ((num5 == 0 || num5 == uint.MaxValue) ? true : false)
			{
				throw new InvalidDataException("Invalid selected item");
			}
		}
		List<CeraPackageCn115.Choice> list = new List<CeraPackageCn115.Choice>();
		int num6 = 0;
		while (num6 < b)
		{
			uint item = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(num));
			uint num5 = item;
			flag = ((num5 == 0 || num5 == uint.MaxValue) ? true : false);
			if (flag || list.Any((CeraPackageCn115.Choice c) => c.Item == item))
			{
				throw new InvalidDataException("Invalid or duplicate avatar option");
			}
			list.Add(new CeraPackageCn115.Choice(item, body[num + 4]));
			num6++;
			num += 5;
		}
		return new SelectionRequest(num3, num4, body[6], body[7], array, list);
	}

	public static byte[] BuildSuccess(uint source, ushort slot, uint consumed, uint extra, IReadOnlyList<Reward> rewards, ReadOnlySpan<byte> trailer)
	{
		bool flag = ((source == 0 || source == uint.MaxValue) ? true : false);
		bool flag2 = flag || consumed == 0;
		if (!flag2)
		{
			int count = rewards.Count;
			bool flag3 = ((count > 1024 || count == 0) ? true : false);
			flag2 = flag3;
		}
		if (flag2 || trailer.Length != 5 || rewards.Any(delegate(Reward r)
		{
			uint item = r.Item;
			return ((item == 0 || item == uint.MaxValue) ? true : false) || r.Quantity == 0;
		}))
		{
			throw new InvalidDataException("Invalid package result");
		}
		byte[] array = new byte[(checked(19 + 15 * rewards.Count + trailer.Length) + 7) / 8 * 8];
		array[0] = 1;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(3), source);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(7), slot);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(9), consumed);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(13), extra);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(17), checked((ushort)rewards.Count));
		for (int num = 0; num < rewards.Count; num++)
		{
			Span<byte> destination = array.AsSpan(19 + num * 15, 15);
			Reward reward = rewards[num];
			BinaryPrimitives.WriteUInt32LittleEndian(destination, reward.Item);
			BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(4), reward.Quantity);
			destination[8] = reward.Flag1;
			destination[9] = reward.Flag2;
			BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(10), reward.Value);
			destination[14] = reward.Flag3;
		}
		trailer.CopyTo(array.AsSpan(19 + rewards.Count * 15));
		return array;
	}

	public static ushort ParseSingle(ReadOnlySpan<byte> body)
	{
		DirectRequest directRequest = ParseDirect(body);
		if (directRequest.Count != 1)
		{
			throw new InvalidDataException("Expected one package");
		}
		return directRequest.Slot;
	}

	public static DirectRequest ParseDirect(ReadOnlySpan<byte> body)
	{
		if (body.Length != 8 || body[6] != 0 || body[7] != 0)
		{
			throw new InvalidDataException("Unverified direct package request");
		}
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(body);
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(2));
		bool flag = num < 3 || num > 32767;
		if (!flag)
		{
			bool flag2 = ((num2 > 10000 || num2 == 0) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid package count or slot");
		}
		return new DirectRequest(num, num2);
	}

	public static byte[] BuildSingleSuccess(uint source, ushort slot, uint reward, uint quantity, ReadOnlySpan<byte> template)
	{
		bool flag = ((source == 0 || source == uint.MaxValue) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			bool flag3 = ((reward == 0 || reward == uint.MaxValue) ? true : false);
			flag2 = flag3;
		}
		if (flag2 || quantity == 0 || template.Length != 40 || !template.Slice(0, 3).SequenceEqual(new byte[3] { 1, 0, 0 }) || BinaryPrimitives.ReadUInt32LittleEndian(template.Slice(9)) != 1 || BinaryPrimitives.ReadUInt16LittleEndian(template.Slice(17)) != 1)
		{
			throw new InvalidDataException("Unverified package result layout");
		}
		byte[] array = template.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(3), source);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(7), slot);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(19), reward);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(23), quantity);
		return array;
	}
}
