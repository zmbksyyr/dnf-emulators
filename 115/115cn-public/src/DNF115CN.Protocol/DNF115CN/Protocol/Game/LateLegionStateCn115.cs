using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace DNF115CN.Protocol.Game;

public static class LateLegionStateCn115
{
	public sealed record Header(ushort NativePrefix, byte Choice, int Status, int Outcome, int Phase, int NativeFollowing);

	public sealed record Stage(byte Index, int Status, int Dungeon);

	public sealed record ForestTail(byte ReselectState, ushort ReselectCount, int NativeValue, ushort NativeTail);

	public sealed record VenusTail(uint RelicMask, byte Submode, byte Native76 = 0, byte Native81 = 0);

	public const ushort ForestNotification = 2563;

	public const ushort ForestHardNotification = 2565;

	public const ushort VenusNotification = 2655;

	public const int ForestLength = 125;

	public const int ForestHardLength = 54;

	public const int VenusLength = 86;

	public static byte[] Forest(Header header, IReadOnlyList<Stage> stages, IReadOnlyList<ModernLegionStateCn115.Operation> history, IReadOnlyList<ModernLegionStateCn115.Operation> offers, ForestTail tail)
	{
		if (stages.Count != 3 || history.Count != 3 || offers.Count != 3)
		{
			throw new ArgumentException("Forest requires three stages, historical operations and offers");
		}
		byte[] array = new byte[125];
		WriteHeader(array, header);
		for (int i = 0; i < 3; i++)
		{
			WriteStage(array.AsSpan(19 + 12 * i), stages[i]);
		}
		for (int j = 0; j < 3; j++)
		{
			WriteOperation(array.AsSpan(55 + 10 * j), history[j]);
			WriteOperation(array.AsSpan(85 + 10 * j), offers[j]);
		}
		array[115] = tail.ReselectState;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(117), tail.ReselectCount);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(119), tail.NativeValue);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(123), tail.NativeTail);
		return array;
	}

	public static byte[] ForestHard(Header header, IReadOnlyList<Stage> stages)
	{
		if (stages.Count != 3)
		{
			throw new ArgumentException("Forest extreme requires three stages");
		}
		byte[] array = new byte[54];
		BinaryPrimitives.WriteUInt16LittleEndian(array, header.NativePrefix);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(2), header.Status);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(6), header.Outcome);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(10), header.Phase);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(14), header.NativeFollowing);
		for (int i = 0; i < 3; i++)
		{
			WriteStage(array.AsSpan(18 + 12 * i), stages[i]);
		}
		return array;
	}

	public static byte[] Venus(Header header, int nativeExtra, IReadOnlyList<Stage> stages, VenusTail? tail = null)
	{
		if (stages.Count != 4)
		{
			throw new ArgumentException("Venus requires four stage records");
		}
		byte[] array = new byte[86];
		WriteHeader(array, header);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(19), nativeExtra);
		for (int i = 0; i < 4; i++)
		{
			WriteStage(array.AsSpan(23 + 12 * i), stages[i]);
		}
		array[85] = tail?.Submode ?? 1;
		if ((object)tail != null)
		{
			if (tail.RelicMask > 127)
			{
				throw new ArgumentException("Invalid Venus relic mask");
			}
			array[76] = tail.Native76;
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(77), tail.RelicMask);
			array[81] = tail.Native81;
		}
		return array;
	}

	internal static void WriteHeader(Span<byte> body, Header header)
	{
		BinaryPrimitives.WriteUInt16LittleEndian(body, header.NativePrefix);
		body[2] = header.Choice;
		BinaryPrimitives.WriteInt32LittleEndian(body.Slice(3), header.Status);
		BinaryPrimitives.WriteInt32LittleEndian(body.Slice(7), header.Outcome);
		BinaryPrimitives.WriteInt32LittleEndian(body.Slice(11), header.Phase);
		BinaryPrimitives.WriteInt32LittleEndian(body.Slice(15), header.NativeFollowing);
	}

	internal static void WriteStage(Span<byte> body, Stage stage)
	{
		body[0] = stage.Index;
		BinaryPrimitives.WriteInt32LittleEndian(body.Slice(4), stage.Status);
		BinaryPrimitives.WriteInt32LittleEndian(body.Slice(8), stage.Dungeon);
	}

	private static void WriteOperation(Span<byte> body, ModernLegionStateCn115.Operation operation)
	{
		BinaryPrimitives.WriteInt16LittleEndian(body, operation.Id);
		BinaryPrimitives.WriteInt16LittleEndian(body.Slice(2), operation.FixedValue);
		BinaryPrimitives.WriteInt16LittleEndian(body.Slice(4), operation.Value);
		BinaryPrimitives.WriteInt16LittleEndian(body.Slice(6), operation.Grade);
		body[8] = operation.Flags;
		body[9] = operation.Padding;
	}
}
