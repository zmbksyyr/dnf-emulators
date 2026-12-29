using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class InaeCn115
{
	public sealed record MapVote(int Id, ushort Kind, ushort Seat, int X, int Y, int Map, byte[] Body);

	public sealed record Location(int Id, int Object, int ReservedObject = 0, int State = 0, byte Penalty = 0, int PlayerCount = 0);

	public sealed record Object(int Type, long[] Values, sbyte Lock, int Location, byte NativeFlag = 0, bool Remove = false)
	{
		public int RigidityPercent { get; set; }

		public int RigidityNativeState { get; set; }
	}

	public sealed record Movement(int X, int Y, byte NativeFlag);

	public sealed record Rigidity(byte NativePrefix, int Object, int Percent, int NativeState, int NativeTail);

	public const ushort Locations = 2753;

	public const ushort Objects = 2754;

	public const ushort Move = 2346;

	public const ushort ObjectRigidity = 2307;

	public const ushort PhaseCoins = 766;

	public const ushort PhaseRevive = 2059;

	public const ushort CombatReport = 2069;

	public const ushort RequestMapVote = 2272;

	public const ushort CastMapVote = 2273;

	public const ushort MapVoteStart = 2618;

	public const ushort MapVoteState = 2619;

	public const ushort MapVoteResult = 2620;

	public static byte[] PhaseRevived(ushort actor, byte nativeTail = 0)
	{
		byte[] array = new byte[8] { 1, 0, 0, 0, 0, 0, 0, 0 };
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(5), actor);
		array[7] = nativeTail;
		return array;
	}

	public static MapVote ParseMapVote(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if ((length != 57 && length != 64) || 1 == 0)
		{
			throw new InvalidDataException("Invalid Inae map vote extent");
		}
		return new MapVote(BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1)), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(5)), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(7)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(9)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(13)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(17)), body.Slice(0, 57).ToArray());
	}

	public static bool ParseMapBallot(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		bool flag = ((length == 2 || length == 8) ? true : false);
		if (!flag || body[1] > 1)
		{
			throw new InvalidDataException("Invalid Inae map ballot");
		}
		return body[1] != 0;
	}

	public static byte[] EncodeMapVoteStart(MapVote request, IReadOnlyCollection<byte> seats)
	{
		byte[] array = request.Body.ToArray();
		array.AsSpan(45, 8).Clear();
		foreach (byte seat in seats)
		{
			if (seat >= 8)
			{
				throw new ArgumentException("Invalid Inae seat");
			}
			array[45 + seat] = 1;
		}
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(53), seats.Count);
		return array;
	}

	public static byte[] EncodeMapVoteState(IReadOnlyDictionary<byte, bool?> choices)
	{
		byte[] array = new byte[40];
		for (byte b = 0; b < 8; b++)
		{
			bool flag = choices.TryGetValue(b, out var value);
			array[b] = (flag ? ((byte)1) : ((byte)0));
			Span<byte> destination = array.AsSpan(8 + 4 * b);
			int value2;
			if (value.HasValue)
			{
				bool valueOrDefault = value == true;
				value2 = (valueOrDefault ? 1 : 0);
			}
			else
			{
				value2 = -1;
			}
			BinaryPrimitives.WriteInt32LittleEndian(destination, value2);
		}
		return array;
	}

	public static byte[] EncodeMapVoteResult(MapVote request, bool moved)
	{
		byte[] array = new byte[7]
		{
			moved ? ((byte)1) : ((byte)0),
			0,
			0,
			0,
			0,
			0,
			0
		};
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(1), request.Id);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(5), request.Kind);
		return array;
	}

	public static byte[] EncodePhaseCoins(int used, int bonus)
	{
		if (used < 0 || bonus < 0)
		{
			throw new ArgumentOutOfRangeException("used");
		}
		if (used > 255 || bonus > 255)
		{
			int num = Math.Min(used, bonus);
			used -= num;
			bonus -= num;
		}
		return checked(new byte[2]
		{
			(byte)used,
			(byte)bonus
		});
	}

	public static byte[] EncodeLocations(IReadOnlyList<Location> rows)
	{
		byte[] array = new byte[checked(4 + rows.Count * 21)];
		BinaryPrimitives.WriteInt32LittleEndian(array, rows.Count);
		int num = 4;
		foreach (Location row in rows)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num), row.Id);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 4), row.Object);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 8), row.ReservedObject);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 12), row.State);
			array[num + 16] = row.Penalty;
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 17), row.PlayerCount);
			num += 21;
		}
		return array;
	}

	public static byte[] EncodeObjects(IReadOnlyList<Object> rows)
	{
		byte[] array = new byte[checked(4 + rows.Count * 99)];
		BinaryPrimitives.WriteInt32LittleEndian(array, rows.Count);
		int num = 4;
		foreach (Object row in rows)
		{
			if (row.Values.Length != 10)
			{
				throw new ArgumentException("Inae object requires ten 64-bit HP fields");
			}
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num), row.Type);
			for (int i = 0; i < 10; i++)
			{
				BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(num + 4 + 8 * i), row.Values[i]);
			}
			array[num + 84] = (byte)row.Lock;
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 85), row.RigidityPercent);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 89), row.RigidityNativeState);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 93), row.Location);
			array[num + 97] = row.NativeFlag;
			array[num + 98] = (row.Remove ? ((byte)1) : ((byte)0));
			num += 99;
		}
		return array;
	}

	public static Movement ParseMovement(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if ((length != 9 && length != 16) || 1 == 0)
		{
			throw new InvalidDataException("Invalid Inae movement length");
		}
		return new Movement(BinaryPrimitives.ReadInt32LittleEndian(body), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4)), body[8]);
	}

	public static Rigidity ParseRigidity(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if ((length != 17 && length != 24) || 1 == 0)
		{
			throw new InvalidDataException("Invalid Inae rigidity length");
		}
		int num = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(5));
		if ((num < 0 || num > 100) ? true : false)
		{
			throw new InvalidDataException("Inae rigidity percentage is outside native bounds");
		}
		return new Rigidity(body[0], BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1)), num, BinaryPrimitives.ReadInt32LittleEndian(body.Slice(9)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(13)));
	}

	public static byte[] MovementResult(Movement movement)
	{
		byte[] array = new byte[10] { 1, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(1), movement.X);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(5), movement.Y);
		array[9] = movement.NativeFlag;
		return array;
	}

	public static byte[] MovementRejected()
	{
		return new byte[3] { 0, 3, 0 };
	}
}
