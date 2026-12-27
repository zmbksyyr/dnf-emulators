using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class AsrahanScriptoriumCn115
{
	public sealed record Choice(byte NativePrefix, bool Continue);

	public sealed record ExclusionSelection(byte NativePrefix, int[] Keys);

	public const ushort ChoiceOpcode = 2200;

	public const ushort ExcludeOpcode = 2201;

	public const ushort KeyOpcode = 2524;

	public const ushort RewardsOpcode = 2525;

	public const ushort ExclusionsOpcode = 2526;

	public const ushort StateOpcode = 2527;

	public static Choice ParseChoice(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		bool flag = ((length == 2 || length == 16) ? true : false);
		if (!flag || body[1] > 1 || body.Slice(2).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid Scriptorium choice");
		}
		return new Choice(body[0], body[1] == 1);
	}

	public static ExclusionSelection ParseExclusions(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		bool flag = ((length == 21 || length == 32) ? true : false);
		if (!flag || body.Slice(21).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid Scriptorium selection extent");
		}
		List<int> list = new List<int>();
		bool flag2 = false;
		for (int i = 0; i < 5; i++)
		{
			int num = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1 + 4 * i));
			if (num == -1)
			{
				flag2 = true;
				continue;
			}
			flag = ((num < 0 || num > 32767) ? true : false);
			if ((flag | flag2) || list.Contains(num))
			{
				throw new InvalidDataException("Invalid Scriptorium reward key");
			}
			list.Add(num);
		}
		return new ExclusionSelection(body[0], list.ToArray());
	}

	public static byte[] ChoiceAccepted(bool continueRun, bool intact, uint nativeReserved = 0u)
	{
		byte[] array = new byte[7] { 1, 0, 0, 0, 0, 0, 0 };
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1), nativeReserved);
		array[5] = (continueRun ? ((byte)1) : ((byte)0));
		array[6] = (intact ? ((byte)1) : ((byte)0));
		return array;
	}

	public static byte[] KeyReady()
	{
		return Array.Empty<byte>();
	}

	public static byte[] ExclusionsAccepted()
	{
		return new byte[1] { 1 };
	}

	public static byte[] Rewards(IReadOnlyList<byte[]> cores)
	{
		if (cores.Count > 32768 || cores.Any((byte[] c) => c.Length != 212 || BinaryPrimitives.ReadInt16LittleEndian(c) < 0 || BinaryPrimitives.ReadUInt32LittleEndian(c.AsSpan(2)) == 0) || cores.Select((byte[] c) => BinaryPrimitives.ReadInt16LittleEndian(c)).Distinct().Count() != cores.Count)
		{
			throw new ArgumentException("Invalid Scriptorium preview");
		}
		byte[] array = new byte[checked(4 + 212 * cores.Count)];
		BinaryPrimitives.WriteInt32LittleEndian(array, cores.Count);
		for (int num = 0; num < cores.Count; num++)
		{
			cores[num].CopyTo(array, 4 + num * 212);
		}
		return array;
	}

	public static byte[] Exclusions(IReadOnlyList<int> candidates, IReadOnlyList<int> system, int required)
	{
		int count = candidates.Count;
		bool flag = ((count < 1 || count > 50) ? true : false);
		bool flag2 = flag || candidates.Any((int k) => (k < 0 || k > 32767) ? true : false) || candidates.Distinct().Count() != candidates.Count || system.Count > 5 || system.Distinct().Count() != system.Count || system.Any((int k) => !candidates.Contains(k));
		if (!flag2)
		{
			bool flag3 = ((required < 0 || required > 5) ? true : false);
			flag2 = flag3;
		}
		if (flag2 || required > candidates.Count - system.Count)
		{
			throw new ArgumentException("Invalid Scriptorium exclusion offer");
		}
		byte[] array = new byte[224];
		for (int num = 0; num < 50; num++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num * 4), (num < candidates.Count) ? candidates[num] : (-1));
		}
		for (int num2 = 0; num2 < 5; num2++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(200 + num2 * 4), (num2 < system.Count) ? system[num2] : (-1));
		}
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(220), required);
		return array;
	}

	public static byte[] State(bool completed, int rareKind)
	{
		if ((rareKind < 0 || rareKind > 2) ? true : false)
		{
			throw new ArgumentOutOfRangeException("rareKind");
		}
		byte[] array = new byte[8];
		BinaryPrimitives.WriteInt32LittleEndian(array, completed ? 1 : 0);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), rareKind);
		return array;
	}
}
