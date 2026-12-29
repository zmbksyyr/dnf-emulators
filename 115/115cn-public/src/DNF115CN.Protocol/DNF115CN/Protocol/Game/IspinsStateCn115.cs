using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class IspinsStateCn115
{
	public sealed record Stage(int Index, int Result);

	public sealed record Operation(short Id, short Value, short Grade, byte Flags = 0, byte Padding = 0);

	public sealed record State(ushort NativePrefix, byte SelectedSlot, int Status, int UiMode, int Phase, int NativeCounter, Stage[] Stages, Operation[] Operations, byte ReselectState, byte NativeTail, ushort ReselectCount);

	public const ushort Notification = 2255;

	public const int BodyLength = 79;

	public static byte[] Encode(State state)
	{
		ArgumentNullException.ThrowIfNull(state, "state");
		if (state.Stages.Length != 4 || state.Operations.Length != 3)
		{
			throw new ArgumentException("The native Ispins notification carries four stage and three operation records.");
		}
		byte[] array = new byte[79];
		BinaryPrimitives.WriteUInt16LittleEndian(array, state.NativePrefix);
		array[2] = state.SelectedSlot;
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(3), state.Status);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(7), state.UiMode);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(11), state.Phase);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(15), state.NativeCounter);
		for (int i = 0; i < state.Stages.Length; i++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(19 + 8 * i), state.Stages[i].Index);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(23 + 8 * i), state.Stages[i].Result);
		}
		for (int j = 0; j < state.Operations.Length; j++)
		{
			Operation operation = state.Operations[j];
			int num = 51 + 8 * j;
			BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(num), operation.Id);
			BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(num + 2), operation.Value);
			BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(num + 4), operation.Grade);
			array[num + 6] = operation.Flags;
			array[num + 7] = operation.Padding;
		}
		array[75] = state.ReselectState;
		array[76] = state.NativeTail;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(77), state.ReselectCount);
		return array;
	}
}
