using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class DestroyedCastleCn115
{
	public sealed record Snapshot(int State, int Result, byte Native8, int ElapsedSeconds, int Native13, int RetryDeadline, byte[] BossFlags);

	public sealed record Cell(int Attribute, byte Steps, byte X, byte Y, bool Revealed, bool Complete);

	public sealed record Pickup(byte Native0, int Seat, int Attribute);

	public const ushort StartCommand = 2008;

	public const ushort PickupCommand = 2009;

	public const ushort UseCommand = 2010;

	public const ushort StateNotification = 2184;

	public const ushort GridNotification = 2185;

	public const ushort PickupNotification = 2186;

	public const ushort UseNotification = 2187;

	public static Snapshot Defaults()
	{
		return new Snapshot(14, 0, 0, 0, 0, 0, new byte[5]);
	}

	public static byte[] State(Snapshot value)
	{
		if (value.ElapsedSeconds < 0 || value.BossFlags.Length != 5)
		{
			throw new ArgumentException("Invalid castle state");
		}
		byte[] array = new byte[26];
		BinaryPrimitives.WriteInt32LittleEndian(array, value.State);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), value.Result);
		array[8] = value.Native8;
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(9), value.ElapsedSeconds);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(13), value.Native13);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(17), value.RetryDeadline);
		value.BossFlags.CopyTo(array, 21);
		return array;
	}

	public static byte[] Rows(byte operation, IReadOnlyList<Cell> rows)
	{
		if (operation > 5 || rows.Count > 255 || rows.Any((Cell r) => r.Attribute < 0))
		{
			throw new ArgumentException("Invalid castle rows");
		}
		byte[] array = new byte[2 + rows.Count * 12];
		array[0] = operation;
		array[1] = (byte)rows.Count;
		for (int num = 0; num < rows.Count; num++)
		{
			Cell cell = rows[num];
			Span<byte> destination = array.AsSpan(2 + num * 12, 12);
			BinaryPrimitives.WriteInt32LittleEndian(destination, cell.Attribute);
			destination[4] = cell.Steps;
			destination[5] = cell.X;
			destination[6] = cell.Y;
			destination[7] = (cell.Revealed ? ((byte)1) : ((byte)0));
			destination[8] = (cell.Complete ? ((byte)1) : ((byte)0));
		}
		return array;
	}

	public static byte[] PickedUp(int seat, int attribute, int replaced)
	{
		byte[] array = new byte[12];
		BinaryPrimitives.WriteInt32LittleEndian(array, seat);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), attribute);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), replaced);
		return array;
	}

	public static byte[] Used(int seat, int attribute)
	{
		byte[] array = new byte[8];
		BinaryPrimitives.WriteInt32LittleEndian(array, seat);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), attribute);
		return array;
	}

	public static Pickup? ReadPickup(ReadOnlySpan<byte> body)
	{
		if (body.Length != 9)
		{
			return null;
		}
		return new Pickup(body[0], BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(5)));
	}

	public static byte? ReadUse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 1)
		{
			return null;
		}
		return body[0];
	}

	public static byte[] StartFailure(ushort error, int nativeFirst, IReadOnlyList<int> actors)
	{
		if (actors.Count != 4)
		{
			throw new ArgumentException("Castle failure requires four actors");
		}
		byte[] array = new byte[23];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(3), nativeFirst);
		for (int i = 0; i < actors.Count; i++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(7 + i * 4), actors[i]);
		}
		return array;
	}
}
