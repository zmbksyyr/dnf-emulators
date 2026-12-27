using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class WeiyangCn115
{
	public sealed record CompassAction(byte Prefix, sbyte Mode, int Slot);

	public sealed record CompassResult(int Error, sbyte Mode, int Slot);

	public sealed record RunState(byte[] Options, byte CommonCount, byte FollowerCount, uint Floor, uint UnverifiedTail);

	public sealed record SelectionState(short Value, ushort Reserved, int First, int Second);

	public const ushort CompassActionOp = 1783;

	public const ushort RunStateOp = 1918;

	public const ushort SelectedCompassOp = 1919;

	public const ushort SelectionStateOp = 2043;

	public const byte OddSpace = 47;

	public const byte CompassSpace = 48;

	public const int CompassCapacity = 100;

	public const int OddBagCapacity = 200;

	public static CompassAction ParseAction(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if ((length != 6 && length != 8) || 1 == 0)
		{
			throw new InvalidDataException("Invalid Weiyang compass action length");
		}
		sbyte b = (sbyte)body[1];
		if ((b < 0 || b > 2) ? true : false)
		{
			throw new InvalidDataException("Unknown Weiyang compass action");
		}
		return new CompassAction(body[0], b, BinaryPrimitives.ReadInt32LittleEndian(body.Slice(2)));
	}

	public static byte[] BuildAction(CompassAction action)
	{
		byte[] array = new byte[6]
		{
			action.Prefix,
			(byte)action.Mode,
			0,
			0,
			0,
			0
		};
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(2), action.Slot);
		ParseAction(array);
		return array;
	}

	public static byte[] BuildResult(CompassResult result)
	{
		sbyte mode = result.Mode;
		if ((mode < 0 || mode > 2) ? true : false)
		{
			throw new ArgumentOutOfRangeException("result");
		}
		byte[] array = new byte[10]
		{
			1,
			0,
			0,
			0,
			0,
			(byte)result.Mode,
			0,
			0,
			0,
			0
		};
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(1), result.Error);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(6), result.Slot);
		return array;
	}

	public static CompassResult ParseResult(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		bool flag = ((length == 10 || length == 16) ? true : false);
		if (!flag || body[0] != 1 || body[5] > 2)
		{
			throw new InvalidDataException("Invalid compass result");
		}
		return new CompassResult(BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1)), (sbyte)body[5], BinaryPrimitives.ReadInt32LittleEndian(body.Slice(6)));
	}

	public static byte[] Failure(ushort code)
	{
		byte[] array = new byte[3];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), code);
		return array;
	}

	public static ushort ParseFailure(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		bool flag = ((length == 3 || length == 8) ? true : false);
		if (!flag || body[0] != 0)
		{
			throw new InvalidDataException("Invalid compass failure");
		}
		return BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(1));
	}

	public static byte[] BuildRunState(RunState state)
	{
		if (state.Options.Length != 8)
		{
			throw new ArgumentException("Expected eight compass option bytes");
		}
		byte[] array = new byte[18];
		state.Options.CopyTo(array, 0);
		array[8] = state.CommonCount;
		array[9] = state.FollowerCount;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(10), state.Floor);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(14), state.UnverifiedTail);
		return array;
	}

	public static RunState ParseRunState(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if ((length != 18 && length != 24 && length != 32) || 1 == 0)
		{
			throw new InvalidDataException("Invalid Weiyang run state");
		}
		return new RunState(body.Slice(0, 8).ToArray(), body[8], body[9], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(10)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(14)));
	}

	public static byte[] BuildSelectionState(SelectionState state)
	{
		byte[] array = new byte[12];
		BinaryPrimitives.WriteInt16LittleEndian(array, state.Value);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(2), state.Reserved);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), state.First);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), state.Second);
		return array;
	}

	public static SelectionState ParseSelectionState(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if ((length != 12 && length != 16 && length != 24) || 1 == 0)
		{
			throw new InvalidDataException("Invalid Weiyang selection state");
		}
		return new SelectionState(BinaryPrimitives.ReadInt16LittleEndian(body), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(8)));
	}

	public static byte[] SelectedCompass(ReadOnlySpan<byte> core)
	{
		if (core.Length != 212)
		{
			throw new ArgumentException("Expected complete compass instance");
		}
		byte[] array = new byte[213];
		core.CopyTo(array.AsSpan(1));
		return array;
	}

	public static byte[] ClearSelection()
	{
		return new byte[1] { 1 };
	}

	public static byte[] RemovedCompass(short slot, ReadOnlySpan<byte> trailer)
	{
		bool flag = ((slot < 0 || slot >= 100) ? true : false);
		if (flag || trailer.Length != 5)
		{
			throw new ArgumentException("Invalid compass removal");
		}
		byte[] array = new byte[220];
		array[0] = 48;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), 1);
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(3), slot);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(5), uint.MaxValue);
		trailer.CopyTo(array.AsSpan(215));
		return array;
	}

	public static byte[]? ParseSelectedCompass(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		bool flag = ((length == 1 || length == 8) ? true : false);
		if (flag && body[0] == 1)
		{
			return null;
		}
		length = body.Length;
		flag = ((length == 213 || length == 216) ? true : false);
		if (flag && body[0] == 0)
		{
			return body.Slice(1, 212).ToArray();
		}
		throw new InvalidDataException("Invalid selected compass notification");
	}
}
