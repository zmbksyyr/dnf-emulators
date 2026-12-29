using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class UpgradeTicketCn115
{
	public sealed record Request(byte Mode, byte TargetSpace, short TargetSlot, uint TargetItem, byte SourceSpace, short SourceSlot, short ProtectionSlot, bool Safe = false);

	public sealed record DestructionReward(short Slot, uint Item, uint Count);

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length < 24 || body.Length % 4 != 0)
		{
			throw new InvalidDataException("Truncated upgrade request");
		}
		int num = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(13));
		if (num < 0 || num > 4096 || ((22 + num + 3) & -4) != body.Length || body[21 + num] > 1 || body.Slice(22 + num).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid upgrade name extent");
		}
		if (BinaryPrimitives.ReadInt32LittleEndian(body.Slice(17 + num)) != -1)
		{
			throw new InvalidDataException("Upgrade request has an additional target");
		}
		return new Request(body[0], body[1], BinaryPrimitives.ReadInt16LittleEndian(body.Slice(2)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4)), body[8], BinaryPrimitives.ReadInt16LittleEndian(body.Slice(9)), BinaryPrimitives.ReadInt16LittleEndian(body.Slice(11)), body[21 + num] == 1);
	}

	public static byte[] Success(Request r, uint remaining, byte previous, byte level, bool won, uint gold, ReadOnlySpan<byte> stateExtension, ReadOnlySpan<byte> trailer, byte method = 1, byte failureResult = 1, short consumedProtectionSlot = -1, IReadOnlyList<DestructionReward>? destructionRewards = null)
	{
		if (stateExtension.Length != 12 || trailer.Length != 5)
		{
			throw new ArgumentException("Invalid upgrade extensions");
		}
		if (destructionRewards == null)
		{
			destructionRewards = Array.Empty<DestructionReward>();
		}
		bool flag = !won && failureResult == 3;
		if (destructionRewards.Count > 255 || (!flag && destructionRewards.Count != 0) || destructionRewards.Any(delegate(DestructionReward x)
		{
			bool flag2 = x.Slot < 0;
			if (!flag2)
			{
				uint item = x.Item;
				bool flag3 = ((item > int.MaxValue || item == 0) ? true : false);
				flag2 = flag3;
			}
			return flag2 || x.Count == 0;
		}))
		{
			throw new ArgumentException("Invalid destruction rewards");
		}
		int num = (flag ? (1 + 10 * destructionRewards.Count) : 0);
		byte[] array = new byte[(42 + num + 3) & -4];
		array[0] = 1;
		array[1] = r.Mode;
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(2), r.SourceSlot);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), remaining);
		if (consumedProtectionSlot < -1)
		{
			throw new ArgumentOutOfRangeException("consumedProtectionSlot");
		}
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(8), consumedProtectionSlot);
		if (method > 1)
		{
			throw new ArgumentOutOfRangeException("method");
		}
		array[10] = method;
		if ((failureResult < 1 || failureResult > 3) ? true : false)
		{
			throw new ArgumentOutOfRangeException("failureResult");
		}
		array[11] = previous;
		array[12] = (byte)((!won) ? failureResult : 0);
		array[13] = level;
		array[14] = r.TargetSpace;
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(15), r.TargetSlot);
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(17), -1);
		int num2 = 19;
		if (flag)
		{
			array[num2++] = checked((byte)destructionRewards.Count);
			foreach (DestructionReward destructionReward in destructionRewards)
			{
				BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(num2), destructionReward.Slot);
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num2 + 2), destructionReward.Item);
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num2 + 6), destructionReward.Count);
				num2 += 10;
			}
		}
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(num2), (short)((method == 0) ? (-1) : 0));
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num2 + 2), (method != 0) ? gold : 0u);
		stateExtension.CopyTo(array.AsSpan(num2 + 6));
		trailer.CopyTo(array.AsSpan(num2 + 18));
		return array;
	}

	public static byte[] Failure(ushort error)
	{
		byte[] array = new byte[4];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		return array;
	}
}
