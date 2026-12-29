using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class FiendWarCn115
{
	public sealed record User(uint Operation, byte Area, uint Character, uint RecoveryUntil);

	public sealed record Monster(byte Area, uint Key, byte Kind, uint Operation);

	public sealed record Enemy(byte Area, uint Key, byte Kind, uint Operation, uint Value);

	public sealed record Timer(byte Area, byte Kind, uint End, uint Remaining);

	public sealed record BossReport(byte Kind, byte Value);

	public const ushort State = 1511;

	public const ushort Warning = 1512;

	public const ushort Users = 1513;

	public const ushort Monsters = 1514;

	public const ushort Enemies = 1515;

	public const ushort Timers = 1516;

	public const ushort Merchant = 1517;

	public const ushort Symbols = 1518;

	public const ushort Boss = 1546;

	public const ushort Signal = 1562;

	public const ushort SignalNotice = 1542;

	public static byte[] EncodeState(byte state, byte phase, bool success)
	{
		if (state > 6)
		{
			throw new ArgumentOutOfRangeException("state");
		}
		return new byte[3]
		{
			state,
			phase,
			success ? ((byte)1) : ((byte)0)
		};
	}

	public static byte[] EncodeWarnings(IReadOnlyList<(byte Area, byte Value)> rows)
	{
		return Rows(rows, delegate(BinaryWriter w, (byte Area, byte Value) r)
		{
			w.Write(r.Area);
			w.Write(r.Value);
		});
	}

	public static byte[] EncodeUsers(IReadOnlyList<User> rows)
	{
		return Rows(rows, delegate(BinaryWriter w, User r)
		{
			Operation(r.Operation);
			w.Write(r.Operation);
			w.Write(r.Area);
			w.Write(r.Character);
			w.Write(r.RecoveryUntil);
		});
	}

	public static byte[] EncodeMonsters(IReadOnlyList<Monster> rows)
	{
		return Rows(rows, delegate(BinaryWriter w, Monster r)
		{
			Operation(r.Operation);
			w.Write(r.Area);
			w.Write(r.Key);
			w.Write(r.Kind);
			w.Write(r.Operation);
		});
	}

	public static byte[] EncodeEnemies(IReadOnlyList<Enemy> rows)
	{
		return Rows(rows, delegate(BinaryWriter w, Enemy r)
		{
			Operation(r.Operation);
			w.Write(r.Area);
			w.Write(r.Key);
			w.Write(r.Kind);
			w.Write(r.Operation);
			w.Write(r.Value);
		});
	}

	public static byte[] EncodeTimers(IReadOnlyList<Timer> rows)
	{
		return Rows(rows, delegate(BinaryWriter w, Timer r)
		{
			w.Write(r.Area);
			w.Write(r.Kind);
			w.Write(r.End);
			w.Write(r.Remaining);
		});
	}

	public static byte[] EncodeMerchant(byte area, uint remaining)
	{
		byte[] obj = new byte[5] { area, 0, 0, 0, 0 };
		BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(1), remaining);
		return obj;
	}

	public static byte[] EncodeSymbols(IReadOnlyList<(int Id, int Value)> rows)
	{
		return Rows(rows, delegate(BinaryWriter w, (int Id, int Value) r)
		{
			w.Write(r.Id);
			w.Write(r.Value);
		});
	}

	public static BossReport ParseBoss(ReadOnlySpan<byte> body)
	{
		if (body.Length != 8)
		{
			throw new InvalidDataException("Fiend War boss report requires two uint32 fields");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body);
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4));
		bool flag = num > 2 || num2 > 100;
		if (!flag)
		{
			bool flag2 = num == 1;
			if (flag2)
			{
				bool flag3 = ((num2 < 5 || num2 > 8) ? true : false);
				flag2 = flag3;
			}
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid Fiend War boss report");
		}
		return new BossReport((byte)num, (byte)num2);
	}

	private static void Operation(uint operation)
	{
		if (operation - 1 > 1)
		{
			throw new ArgumentOutOfRangeException("operation");
		}
	}

	private static byte[] Rows<T>(IReadOnlyList<T> rows, Action<BinaryWriter, T> append)
	{
		if (rows.Count > 255)
		{
			throw new ArgumentOutOfRangeException("rows");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)rows.Count);
		foreach (T row in rows)
		{
			append(binaryWriter, row);
		}
		return memoryStream.ToArray();
	}
}
