using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class DiamondVendingCn115
{
	public sealed record Request(uint Machine, uint Group, short Slot, byte Count);

	public sealed record Reward(byte Space, byte[] Core, uint Count);

	public const ushort OpCode = 215;

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16)
		{
			throw new InvalidDataException("Invalid vending request size");
		}
		Request request = new Request(BinaryPrimitives.ReadUInt32LittleEndian(body), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4)), BinaryPrimitives.ReadInt16LittleEndian(body.Slice(8)), body[10]);
		bool flag = request.Machine == 0 || request.Group == 0 || request.Slot < 0;
		if (!flag)
		{
			byte count = request.Count;
			bool flag2 = ((count == 1 || count == 10) ? true : false);
			flag = !flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid vending request");
		}
		return request;
	}

	public static byte[] Failure(ushort code = 1)
	{
		return new byte[3]
		{
			0,
			(byte)code,
			(byte)(code >> 8)
		};
	}

	public static byte[] Success(short slot, uint remaining, IReadOnlyList<Reward> rewards)
	{
		bool flag = slot < 0;
		if (!flag)
		{
			int count = rewards.Count;
			bool flag2 = ((count < 1 || count > 100) ? true : false);
			flag = flag2;
		}
		if (flag || rewards.Any(delegate(Reward r)
		{
			bool flag3 = r.Core.Length != 212 || r.Count == 0;
			if (!flag3)
			{
				byte space = r.Space;
				bool flag4 = ((space == 0 || space == 6) ? true : false);
				flag3 = !flag4;
			}
			return flag3;
		}))
		{
			throw new InvalidDataException("Unsupported vending response projection");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)1);
		binaryWriter.Write(slot);
		binaryWriter.Write(remaining);
		binaryWriter.Write((ushort)rewards.Count);
		foreach (Reward reward in rewards)
		{
			binaryWriter.Write(reward.Space);
			if (reward.Space == 6)
			{
				binaryWriter.Write(BinaryPrimitives.ReadUInt32LittleEndian(reward.Core.AsSpan(2)));
			}
			else
			{
				binaryWriter.Write(reward.Core);
			}
			binaryWriter.Write(reward.Count);
		}
		return memoryStream.ToArray();
	}
}
