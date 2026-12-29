using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace DNF115CN.Protocol.Game;

public static class ModernLegionStateCn115
{
	public sealed record Header(ushort NativePrefix, byte SelectedSlot, int Status, int UiMode, int Phase, int NativeCounter, int NativeExtra);

	public sealed record Stage(int Index, int Result);

	public sealed record DuskyStage(byte Index, byte Padding1, byte Padding2, byte Padding3, int NativeFirst, int NativeSecond);

	public sealed record Operation(short Id, short FixedValue, short Value, short Grade, byte Flags = 0, byte Padding = 0);

	public sealed record Tail(byte ReselectState, byte NativePadding, ushort ReselectCount);

	public const ushort CloisterNotification = 2314;

	public const ushort DuskyNotification = 2467;

	public const int CloisterLength = 107;

	public const int DuskyLength = 133;

	public static byte[] Cloister(Header header, IReadOnlyList<Stage> stages, IReadOnlyList<Operation> offers, Tail tail)
	{
		if (stages.Count != 5 || offers.Count != 4)
		{
			throw new ArgumentException("Cloister requires five stage and four operation records");
		}
		byte[] array = new byte[107];
		WriteHeader(array, header);
		for (int i = 0; i < stages.Count; i++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(23 + 8 * i), stages[i].Index);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(27 + 8 * i), stages[i].Result);
		}
		for (int j = 0; j < offers.Count; j++)
		{
			WriteOperation(array.AsSpan(63 + 10 * j), offers[j]);
		}
		WriteTail(array.AsSpan(103), tail);
		return array;
	}

	public static byte[] Dusky(Header header, IReadOnlyList<DuskyStage> stages, IReadOnlyList<Operation> selected, IReadOnlyList<Operation> offers, Tail tail)
	{
		if (stages.Count != 3 || selected.Count != 3 || offers.Count != 4)
		{
			throw new ArgumentException("Dusky requires three stage, three historical and four offered operation records");
		}
		byte[] array = new byte[133];
		WriteHeader(array, header);
		for (int i = 0; i < stages.Count; i++)
		{
			int num = 23 + 12 * i;
			DuskyStage duskyStage = stages[i];
			array[num] = duskyStage.Index;
			array[num + 1] = duskyStage.Padding1;
			array[num + 2] = duskyStage.Padding2;
			array[num + 3] = duskyStage.Padding3;
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 4), duskyStage.NativeFirst);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 8), duskyStage.NativeSecond);
		}
		for (int j = 0; j < selected.Count; j++)
		{
			WriteOperation(array.AsSpan(59 + 10 * j), selected[j]);
		}
		for (int k = 0; k < offers.Count; k++)
		{
			WriteOperation(array.AsSpan(89 + 10 * k), offers[k]);
		}
		WriteTail(array.AsSpan(129), tail);
		return array;
	}

	private static void WriteHeader(Span<byte> body, Header header)
	{
		BinaryPrimitives.WriteUInt16LittleEndian(body, header.NativePrefix);
		body[2] = header.SelectedSlot;
		BinaryPrimitives.WriteInt32LittleEndian(body.Slice(3), header.Status);
		BinaryPrimitives.WriteInt32LittleEndian(body.Slice(7), header.UiMode);
		BinaryPrimitives.WriteInt32LittleEndian(body.Slice(11), header.Phase);
		BinaryPrimitives.WriteInt32LittleEndian(body.Slice(15), header.NativeCounter);
		BinaryPrimitives.WriteInt32LittleEndian(body.Slice(19), header.NativeExtra);
	}

	private static void WriteOperation(Span<byte> body, Operation operation)
	{
		BinaryPrimitives.WriteInt16LittleEndian(body, operation.Id);
		BinaryPrimitives.WriteInt16LittleEndian(body.Slice(2), operation.FixedValue);
		BinaryPrimitives.WriteInt16LittleEndian(body.Slice(4), operation.Value);
		BinaryPrimitives.WriteInt16LittleEndian(body.Slice(6), operation.Grade);
		body[8] = operation.Flags;
		body[9] = operation.Padding;
	}

	private static void WriteTail(Span<byte> body, Tail tail)
	{
		body[0] = tail.ReselectState;
		body[1] = tail.NativePadding;
		BinaryPrimitives.WriteUInt16LittleEndian(body.Slice(2), tail.ReselectCount);
	}
}
