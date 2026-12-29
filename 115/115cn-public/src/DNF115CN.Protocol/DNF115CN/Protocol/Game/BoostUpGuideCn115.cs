using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class BoostUpGuideCn115
{
	public sealed record Request(uint[] Steps);

	public sealed record State(uint PackedState, byte Flags);

	public sealed record Entry(byte Category, uint Step, byte GuideState, byte MissionState);

	public const uint EventType = 662u;

	public const ushort ClaimCommand = 680;

	public const ushort GuideCommand = 681;

	public const ushort StateNotification = 2638;

	public const ushort ListNotification = 2639;

	public static byte[] BuildRequest(ushort opcode, IReadOnlyList<uint> steps)
	{
		int num = RequestBlock(opcode);
		if (steps.Count == 0 || steps.Any((uint s) => s == 0))
		{
			throw new ArgumentException("Current BoostUp requests require positive step IDs");
		}
		byte[] array;
		checked
		{
			array = new byte[unchecked(checked(4 + 4 * steps.Count + num - 1) / num) * num];
			BinaryPrimitives.WriteUInt32LittleEndian(array, 662u);
		}
		for (int num2 = 0; num2 < steps.Count; num2++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4 + 4 * num2), steps[num2]);
		}
		return array;
	}

	public static Request ParseRequest(ushort opcode, ReadOnlySpan<byte> body)
	{
		int num = RequestBlock(opcode);
		if (body.Length < 8 || body.Length % num != 0 || BinaryPrimitives.ReadUInt32LittleEndian(body) != 662)
		{
			throw new InvalidDataException("Unsupported current BoostUp command body");
		}
		List<uint> list = new List<uint>();
		bool flag = false;
		for (int i = 4; i < body.Length; i += 4)
		{
			uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(i));
			if (num2 == 0)
			{
				flag = true;
				continue;
			}
			if (flag)
			{
				throw new InvalidDataException("Nonzero BoostUp command word after its zero tail");
			}
			list.Add(num2);
		}
		if (list.Count == 0)
		{
			throw new InvalidDataException("Missing BoostUp step vector");
		}
		checked
		{
			int num3 = 4 + 4 * list.Count;
			if (body.Length != unchecked(checked(num3 + num - 1) / num) * num)
			{
				throw new InvalidDataException("Unexpected BoostUp command vector tail");
			}
			return new Request(list.ToArray());
		}
	}

	private static int RequestBlock(ushort opcode)
	{
		return opcode switch
		{
			680 => 8, 
			681 => 16, 
			_ => throw new ArgumentOutOfRangeException("opcode"), 
		};
	}

	public static byte[] BuildAcceptedReply(ushort opcode, uint step)
	{
		int num = RequestBlock(opcode);
		if ((step < 1 || step > 11) ? true : false)
		{
			throw new ArgumentOutOfRangeException("step");
		}
		byte[] array = new byte[(45 + num - 1) / num * num];
		array[0] = 1;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1), 662u);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(5), step);
		return array;
	}

	public static byte[] BuildCapacityRejectedClaim()
	{
		byte[] array = new byte[8];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), 118);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(3), 662u);
		return array;
	}

	public static uint[] ParseAcceptedReply(ushort opcode, ReadOnlySpan<byte> body)
	{
		RequestBlock(opcode);
		if (body.Length < 45 || body[0] != 1 || BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1)) != 662)
		{
			throw new InvalidDataException("Unsupported current BoostUp accepted reply");
		}
		uint[] array = new uint[10];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5 + 4 * i));
		}
		return array;
	}

	public static byte[] BuildState(State state)
	{
		byte[] array = new byte[8];
		BinaryPrimitives.WriteUInt32LittleEndian(array, state.PackedState);
		array[4] = state.Flags;
		return array;
	}

	public static State ParseState(ReadOnlySpan<byte> body)
	{
		if (body.Length < 5)
		{
			throw new InvalidDataException("Truncated BoostUp state");
		}
		return new State(BinaryPrimitives.ReadUInt32LittleEndian(body), body[4]);
	}

	public static byte[] BuildList(IReadOnlyList<Entry> entries)
	{
		byte[] array;
		checked
		{
			array = new byte[unchecked(checked(4 + 7 * entries.Count + 7) / 8) * 8];
			BinaryPrimitives.WriteUInt32LittleEndian(array, (uint)entries.Count);
		}
		for (int i = 0; i < entries.Count; i++)
		{
			int num = 4 + 7 * i;
			Entry entry = entries[i];
			array[num] = entry.Category;
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 1), entry.Step);
			array[num + 5] = entry.GuideState;
			array[num + 6] = entry.MissionState;
		}
		return array;
	}

	public static Entry[] ParseList(ReadOnlySpan<byte> body)
	{
		if (body.Length < 4)
		{
			throw new InvalidDataException("Truncated BoostUp guide count");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body);
		if (num > (body.Length - 4) / 7)
		{
			throw new InvalidDataException("Truncated BoostUp guide rows");
		}
		Entry[] array = new Entry[checked((int)num)];
		for (int i = 0; i < array.Length; i++)
		{
			int num2 = 4 + 7 * i;
			array[i] = new Entry(body[num2], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(num2 + 1)), body[num2 + 5], body[num2 + 6]);
		}
		return array;
	}
}
