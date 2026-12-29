using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class MeisterCn115
{
	public sealed record Snapshot(int Phase, int State, int Result, int RemainingSeconds, int Native10, int RetryDeadline, byte Native18, int Part, byte Native1D, int[] Native1E, int[] NamedMonsters, byte[] Peers, int[] Native5E, int[] Native7E, int Native9E);

	public const ushort StartCommand = 1987;

	public const ushort SkipCommand = 1991;

	public const ushort StateNotification = 2173;

	public const ushort PeerNotification = 2236;

	public const ushort EventNotification = 2240;

	public const int StateLength = 162;

	public static bool EmptyCommand(ReadOnlySpan<byte> body)
	{
		return body.IsEmpty;
	}

	public static byte[] StartFailure(ushort code, IReadOnlyList<int> actors)
	{
		if (actors.Count != 4)
		{
			throw new ArgumentException("Laboratory failure requires four actor positions");
		}
		byte[] array = new byte[19];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), code);
		for (int i = 0; i < actors.Count; i++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(3 + i * 4), actors[i]);
		}
		return array;
	}

	public static Snapshot Defaults()
	{
		return new Snapshot(-1, 14, 0, 0, 0, 0, 0, 4, 0, new int[4] { 4, 4, 4, 4 }, new int[4], Enumerable.Repeat(byte.MaxValue, 32).ToArray(), new int[8], new int[8], 0);
	}

	public static byte[] State(Snapshot value)
	{
		if (value.Native1E.Length != 4 || value.NamedMonsters.Length != 4 || value.Peers.Length != 32 || value.Native5E.Length != 8 || value.Native7E.Length != 8 || value.RemainingSeconds < 0)
		{
			throw new ArgumentException("Invalid laboratory state extent");
		}
		byte[] body = new byte[162];
		Write(0, value.Phase);
		Write(4, value.State);
		Write(8, value.Result);
		Write(12, value.RemainingSeconds);
		Write(16, value.Native10);
		Write(20, value.RetryDeadline);
		body[24] = value.Native18;
		Write(25, value.Part);
		body[29] = value.Native1D;
		for (int i = 0; i < 4; i++)
		{
			Write(30 + i * 4, value.Native1E[i]);
			Write(46 + i * 4, value.NamedMonsters[i]);
		}
		value.Peers.CopyTo(body, 62);
		for (int j = 0; j < 8; j++)
		{
			Write(94 + j * 4, value.Native5E[j]);
			Write(126 + j * 4, value.Native7E[j]);
		}
		Write(158, value.Native9E);
		return body;
		void Write(int at, int n)
		{
			BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(at), n);
		}
	}
}
